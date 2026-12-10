using System;
using System.IO;
using VRage.FileSystem;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Editor;

public enum SceneBackground
{
    World,
    Grey,
    White,
}

/// <summary>
/// The editor's look of the world: an optional plain backdrop instead of the sky, a light direction of the user's
/// choice instead of the sun, and the strength of the sun and of the ambient light. Applied to the render environment
/// the game sends every frame (<see cref="Patches.SceneEnvironmentPatch"/>), so nothing has to be restored on close.
/// </summary>
public static class Scene
{
    private static SceneBackground lastBackground = SceneBackground.World;

    /// <summary>Direction towards the light in world space, set every frame by the editor while a custom light is on.</summary>
    public static Vector3D? LightDirection { get; set; }

    /// <summary>The light direction for the configured angles, in the orbit camera's frame.</summary>
    public static Vector3D ComputeLightDirection(OrbitCamera camera, Config config)
    {
        var azimuth = MathHelper.ToRadians(config.LightAzimuth) + (config.LightFollowsCamera ? camera.Yaw : 0.0);
        var elevation = MathHelper.ToRadians(config.LightElevation);
        var local = new Vector3D(Math.Cos(elevation) * Math.Sin(azimuth), Math.Sin(elevation), Math.Cos(elevation) * Math.Cos(azimuth));
        return Vector3D.Normalize(Vector3D.TransformNormal(local, camera.Frame));
    }

    /// <summary>Changes the environment the game is about to send to the renderer. Returns true to reset eye adaptation.</summary>
    public static bool Apply(ref MyEnvironmentData data)
    {
        var config = Config.Current;
        var light = data.EnvironmentLight;

        if (config.CustomLight && LightDirection.HasValue)
            light.SunLightDirection = -(Vector3)LightDirection.Value;

        // The sun's (or the custom light's) brightness. The game applies the sector's sun intensity the same way,
        // and the renderer turns the sun off by zeroing this colour.
        light.SunColorRaw *= Math.Max(0f, config.SunIntensity);

        var ambient = Math.Max(0f, config.AmbientIntensity);
        var background = config.Background;
        if (background != SceneBackground.World)
        {
            var skybox = Backdrop.GetPath(background, out var brightness, out var backdropAmbient);
            ambient *= backdropAmbient;
            if (skybox != null)
            {
                data.Skybox = skybox;
                data.SkyboxOrientation = Quaternion.Identity;

                // No sun disc on a plain backdrop. The exposure is fixed then (BackdropExposurePatch), the brightness
                // is tuned for a mid grey and a near white on screen.
                light.SunDiscIntensity = 0f;
                light.SkyboxBrightness *= brightness;
            }
        }

        light.AmbientDiffuseFactor *= ambient;
        light.AmbientSpecularFactor *= ambient;
        light.AmbientForwardPass *= ambient;

        data.EnvironmentLight = light;

        // Switching between a dark sky and a bright backdrop would otherwise take seconds to adjust to
        var changed = background != lastBackground;
        lastBackground = background;
        return changed;
    }

    /// <summary>
    /// Plain cubemaps for the backdrop, written once into the game's user data folder. The renderer also loads
    /// "&lt;name&gt;Indirect.dds" next to the sky for the ambient light, so both are written.
    /// </summary>
    private static class Backdrop
    {
        /// <param name="background">A plain backdrop.</param>
        /// <param name="brightness">Sky brightness factor that gives a mid grey or a near white on screen.</param>
        /// <param name="ambient">
        /// Ambient light factor. The backdrop lights the ship as ambient light, a white one so much that the ship
        /// looks hazy, so it's turned down to look like it does on grey.
        /// </param>
        public static string GetPath(SceneBackground background, out float brightness, out float ambient)
        {
            byte shade;
            (shade, brightness, ambient) = background switch
            {
                SceneBackground.Grey => ((byte)128, 1.65f, 1f),
                SceneBackground.White => ((byte)255, 2.9f, 0.12f),
                _ => ((byte)0, 1f, 1f),
            };

            if (shade == 0)
                return null;

            // The shade is part of the name, the renderer keeps textures by path
            var name = $"Drydock{background}{shade}";

            try
            {
                var folder = Path.Combine(MyFileSystem.UserDataPath, "Storage", Plugin.Name);
                var path = Path.Combine(folder, name + ".dds");
                var indirect = Path.Combine(folder, name + "Indirect.dds");
                if (!File.Exists(path) || !File.Exists(indirect))
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllBytes(path, UniformCubemap(shade));
                    File.WriteAllBytes(indirect, UniformCubemap(shade));
                }

                return path;
            }
            catch (Exception e)
            {
                MyLog.Default.WriteLine($"{Plugin.Name}: could not write the backdrop texture: {e}");
                return null;
            }
        }

        /// <summary>A 4 x 4 uncompressed BGRA cubemap of one shade of grey, with a single mip level.</summary>
        private static byte[] UniformCubemap(byte shade)
        {
            const int size = 4;
            const int faces = 6;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);

            writer.Write(0x20534444); // "DDS "
            writer.Write(124); // header size
            writer.Write(0x1 | 0x2 | 0x4 | 0x8 | 0x1000 | 0x20000); // caps, height, width, pitch, pixel format, mip count
            writer.Write(size); // height
            writer.Write(size); // width
            writer.Write(size * 4); // pitch
            writer.Write(0); // depth
            writer.Write(1); // mip levels
            for (var i = 0; i < 11; i++)
                writer.Write(0); // reserved

            // Pixel format: 32 bit BGRA
            writer.Write(32);
            writer.Write(0x1 | 0x40); // alpha pixels, RGB
            writer.Write(0); // no FourCC
            writer.Write(32);
            writer.Write(0x00FF0000);
            writer.Write(0x0000FF00);
            writer.Write(0x000000FF);
            writer.Write(unchecked((int)0xFF000000));

            writer.Write(0x8 | 0x1000 | 0x400000); // complex, texture, mipmap
            writer.Write(0x200 | 0xFC00); // cubemap with all six faces
            writer.Write(0);
            writer.Write(0);
            writer.Write(0); // reserved

            for (var i = 0; i < faces * size * size; i++)
            {
                writer.Write(shade);
                writer.Write(shade);
                writer.Write(shade);
                writer.Write((byte)255);
            }

            writer.Flush();
            return stream.ToArray();
        }
    }
}
