using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRageMath;

namespace ClientPlugin.Editor;

public static partial class Overlay
{
    /// <summary>
    /// What of a grid the camera sees: whatever no cell of the grid is in front of, a block's or an unbuilt one of a
    /// shell. Whole cells stand for blocks, so a slope or a window hides what is behind it.
    /// </summary>
    private readonly struct CellSight
    {
        // Pieces a line is split into at most, each tested on its own
        private const int MaxPieces = 256;

        private readonly Occupancy occupancy;
        private readonly HashSet<Vector3I> unbuilt;
        private readonly MatrixD worldToCells;
        private readonly Vector3D? camera;
        private readonly Vector3I min;
        private readonly Vector3I max;

        // The cells' bounds as a box, in cells
        private readonly Vector3D low;
        private readonly Vector3D high;

        // The sight of each grid's blocks, kept until the camera or the grid moves or the grid's blocks change
        private sealed class KeptSight
        {
            public Occupancy Occupancy;
            public MatrixD World;
            public Vector3D? Camera;
            public CellSight Sight;
        }

        private static readonly ConditionalWeakTable<MyCubeGrid, KeptSight> KeptSights = new ConditionalWeakTable<MyCubeGrid, KeptSight>();

        /// <summary>What of the grid's blocks the camera sees from where it is now.</summary>
        public static CellSight Of(MyCubeGrid grid)
        {
            var occupancy = Occupancy.Of(grid);
            var world = WorldOf(grid);
            var position = MySector.MainCamera?.Position;
            var kept = KeptSights.GetOrCreateValue(grid);
            if (kept.Occupancy == occupancy && kept.World.Equals(world) && Nullable.Equals(kept.Camera, position))
                return kept.Sight;

            var worldToCells = MatrixD.Invert(world) * MatrixD.CreateScale(1.0 / grid.GridSize);
            Vector3D? camera = position.HasValue ? Vector3D.Transform(position.Value, worldToCells) : null;
            kept.Occupancy = occupancy;
            kept.World = world;
            kept.Camera = position;
            kept.Sight = new CellSight(occupancy, null, occupancy.Min, occupancy.Max, worldToCells, camera);
            return kept.Sight;
        }

        /// <param name="unbuilt">Cells no block is in that hide what is behind them too.</param>
        /// <param name="min">The least corner of the bounds of the blocks' and the unbuilt cells.</param>
        /// <param name="camera">Where the camera is, in cells.</param>
        public CellSight(Occupancy occupancy, HashSet<Vector3I> unbuilt, Vector3I min, Vector3I max, MatrixD worldToCells, Vector3D? camera)
        {
            this.occupancy = occupancy;
            this.unbuilt = unbuilt;
            this.worldToCells = worldToCells;
            this.camera = camera;
            this.min = min;
            this.max = max;
            low = (Vector3D)min - 0.5;
            high = (Vector3D)max + 0.5;
        }

        /// <summary>The face of the cell toward <paramref name="side"/> is turned to the camera with nothing in front of it.</summary>
        public bool Sees(Vector3I cell, Vector3I side)
        {
            if (!camera.HasValue)
                return true;

            var normal = (Vector3D)(Vector3)side;
            var face = (Vector3D)cell + normal * 0.5;
            return Vector3D.Dot(camera.Value - face, normal) > 0 && !IsBlocked(face + normal * 1e-4, camera.Value);
        }

        /// <summary>
        /// Adds the line in the world, looked at about a cell at a time: in <paramref name="color"/> where nothing is in
        /// front of it and faint where the grid is, each straight stretch as one line.
        /// </summary>
        public void Split(Vector3D from, Vector3D to, ScreenLines lines, Color color)
        {
            if (!camera.HasValue)
            {
                lines.Add(from, to, color);
                return;
            }

            var a = Vector3D.Transform(from, worldToCells);
            var b = Vector3D.Transform(to, worldToCells);
            var pieces = (int)Math.Min(MaxPieces, Math.Max(1, Math.Ceiling(Vector3D.Distance(a, b))));
            var runStart = 0;
            var runHidden = IsPieceHidden(a, b, 0, pieces);
            for (var i = 1; i <= pieces; i++)
            {
                var pieceHidden = i < pieces && IsPieceHidden(a, b, i, pieces);
                if (i < pieces && pieceHidden == runHidden)
                    continue;

                var start = Vector3D.Lerp(from, to, (double)runStart / pieces);
                var end = Vector3D.Lerp(from, to, (double)i / pieces);
                if (runHidden)
                    lines.AddFaint(start, end, color);
                else
                    lines.Add(start, end, color);
                runStart = i;
                runHidden = pieceHidden;
            }
        }

        // The piece's middle, a little toward the camera, so a line along a block's surface counts as in front of it
        private bool IsPieceHidden(Vector3D a, Vector3D b, int piece, int pieces)
        {
            var middle = Vector3D.Lerp(a, b, (piece + 0.5) / pieces);
            return IsBlocked(middle + Vector3D.Normalize(camera.Value - middle) * 1e-3, camera.Value);
        }

        /// <summary>A cell is taken on the way from <paramref name="from"/> to <paramref name="to"/> (in cells), stepping from cell to cell.</summary>
        private bool IsBlocked(Vector3D from, Vector3D to)
        {
            // Only the part of the way among the grid's cells
            var direction = to - from;
            double enter = 0, exit = 1;
            if (!Clip(from.X, direction.X, low.X, high.X, ref enter, ref exit) || !Clip(from.Y, direction.Y, low.Y, high.Y, ref enter, ref exit) ||
                !Clip(from.Z, direction.Z, low.Z, high.Z, ref enter, ref exit))
                return false;

            var entry = from + direction * enter;
            var current = Vector3I.Min(Vector3I.Max(new Vector3I((int)Math.Floor(entry.X + 0.5), (int)Math.Floor(entry.Y + 0.5), (int)Math.Floor(entry.Z + 0.5)), min), max);
            var step = new Vector3I(Math.Sign(direction.X), Math.Sign(direction.Y), Math.Sign(direction.Z));
            var next = new Vector3D(NextBoundary(from.X, current.X, step.X, direction.X), NextBoundary(from.Y, current.Y, step.Y, direction.Y),
                NextBoundary(from.Z, current.Z, step.Z, direction.Z));
            var delta = new Vector3D(step.X == 0 ? double.MaxValue : Math.Abs(1 / direction.X), step.Y == 0 ? double.MaxValue : Math.Abs(1 / direction.Y),
                step.Z == 0 ? double.MaxValue : Math.Abs(1 / direction.Z));

            for (var steps = max.X - min.X + max.Y - min.Y + max.Z - min.Z + 3; steps > 0; steps--)
            {
                if (occupancy.Contains(current) || (unbuilt != null && unbuilt.Contains(current)))
                    return true;

                if (next.X <= next.Y && next.X <= next.Z)
                {
                    if (next.X > exit)
                        return false;
                    current.X += step.X;
                    next.X += delta.X;
                }
                else if (next.Y <= next.Z)
                {
                    if (next.Y > exit)
                        return false;
                    current.Y += step.Y;
                    next.Y += delta.Y;
                }
                else
                {
                    if (next.Z > exit)
                        return false;
                    current.Z += step.Z;
                    next.Z += delta.Z;
                }
            }

            return false;
        }

        /// <summary>Narrows [enter, exit] along the way to where it is between low and high on one axis, false when nothing is left.</summary>
        private static bool Clip(double start, double along, double low, double high, ref double enter, ref double exit)
        {
            if (Math.Abs(along) < 1e-12)
                return start >= low && start <= high;

            var t0 = (low - start) / along;
            var t1 = (high - start) / along;
            enter = Math.Max(enter, Math.Min(t0, t1));
            exit = Math.Min(exit, Math.Max(t0, t1));
            return enter <= exit;
        }

        // Along the way, where it leaves the cell on one axis
        private static double NextBoundary(double from, int cell, int step, double direction) =>
            step == 0 ? double.MaxValue : (cell + 0.5 * step - from) / direction;
    }
}
