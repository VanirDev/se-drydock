using System.Collections.Generic;
using System.Reflection;
using ClientPlugin.Editor;
using ClientPlugin.Editor.ShipCores;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Layouts;
using HarmonyLib;
using Sandbox.Graphics.GUI;
using VRage.Plugins;

// Define assembly version when compiled by Pulsar
#if !LOCAL_BUILD
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

#endif
namespace ClientPlugin;

// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin
{
    public const string Name = "Drydock";
    public const string RepositoryUrl = "https://github.com/VanirDev/se-drydock";
    public static Plugin Instance { get; private set; }
    private SettingsGenerator settingsGenerator;

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    public void Init(object gameInstance)
    {
        Instance = this;
        Instance.settingsGenerator = new SettingsGenerator();

        // History, held back splits and the listed skins belong to the world they were made in
        Sandbox.Game.World.MySession.OnUnloading += () =>
        {
            UndoHistory.Clear();
            Patches.DeferSplitsPatch.Forget();
            ColorPalette.Forget();
            ScfApi.Forget();
            CoreLimits.Forget();
            HandCheck.Clear();
        };

        // The Ship Core Framework mod offers its API from each session it runs in
        ScfApi.Register();

        // The grid storage entries the editor keeps, saved with grids
        GridStorage.Register(Subassemblies.Key);
        GridStorage.Register(RotationalSymmetry.Key);

        var harmony = new Harmony(Name);
        harmony.PatchAll(Assembly.GetExecutingAssembly());
    }

    /// <summary>
    /// Pulsar (2.4 and newer) hands over the files Drydock.xml lists as assets, by name, after making the plugin and
    /// before <see cref="Init"/>.
    /// </summary>
    // ReSharper disable once UnusedMember.Global
    public void LoadAssets(IReadOnlyDictionary<string, string> assets)
    {
        if (assets.TryGetValue(Changelog.AssetName, out var changelog))
            Changelog.FilePath = changelog;
    }

    public void Dispose()
    {
        // IMPORTANT: Do NOT call harmony.UnpatchAll() here! It may break other plugins.

        Instance = null;
    }

    public void Update()
    {
        DrydockController.Update();
    }

    // ReSharper disable once UnusedMember.Global
    public void OpenConfigDialog()
    {
        Instance.settingsGenerator.SetLayout<Simple>();
        MyGuiSandbox.AddScreen(Instance.settingsGenerator.Dialog);
    }
}
