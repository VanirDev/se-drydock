using System.Collections.Generic;
using Sandbox.Game.Entities.Cube;

namespace ClientPlugin.Editor;

/// <summary>
/// The one rule for what acting on blocks acts on, in every tool (selecting, moving, removing with or without a
/// block in hand, painting): the blocks with the rest of their subassemblies, as a subassembly acts as one block,
/// then the symmetric copies of all of them (<see cref="Symmetry.Split"/>).
/// </summary>
public static class Targets
{
    public static SymmetrySplit Of(IEnumerable<MySlimBlock> blocks) => Symmetry.Split(Subassemblies.Expand(blocks));

    public static SymmetrySplit Of(MySlimBlock block) => Of(new[] { block });

    /// <summary>The block alone and its symmetric copies, for Alt + click (a single block of a subassembly).</summary>
    public static SymmetrySplit OfSingle(MySlimBlock block) => Symmetry.Split(new[] { block });
}
