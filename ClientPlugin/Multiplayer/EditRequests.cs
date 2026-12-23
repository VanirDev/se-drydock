using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Editor;
using Sandbox.Game.Entities.Cube;
using VRage.Utils;

namespace ClientPlugin.Multiplayer;

/// <summary>Guests' edits on their way to the host, and the host's answers.</summary>
public static class EditRequests
{
    // An answer may take until a paste has landed
    private const int AnswerFrames = 15 * 60;

    // The blocks of an answer may come later than the answer: a new grid is sent on its own
    private const int BlocksFrames = 10 * 60;

    // Sent as their place in the list
    private static readonly List<(Type Type, Func<Edit> Create)> Kinds = new List<(Type, Func<Edit>)>
    {
        Kind<RemoveEdit>(),
        Kind<MoveEdit>(),
        Kind<CopyEdit>(),
        Kind<PaintEdit>(),
        Kind<StrokeEdit>(),
        Kind<UndoEdit>(),
        Kind<MakeSubassemblyEdit>(),
        Kind<ChangeSubassembliesEdit>(),
        Kind<PlaneEdit>(),
        Kind<RotationEdit>(),
        Kind<PasteEdit>(),
        Kind<CheckSplitsEdit>(),
    };

    private sealed class Answer
    {
        public Action<EditResult> Done;
        public EditResult Result;
        public BlockSet Blocks;
        public int Frames;
    }

    private static readonly Dictionary<int, Action<EditResult>> Asked = new Dictionary<int, Action<EditResult>>();
    private static readonly Dictionary<int, int> AskedAt = new Dictionary<int, int>();
    private static readonly List<Answer> Answers = new List<Answer>();
    private static int last;
    private static int frame;

    private static (Type, Func<Edit>) Kind<T>() where T : Edit, new() => (typeof(T), () => new T());

    public static void Reset()
    {
        Asked.Clear();
        AskedAt.Clear();
        Answers.Clear();
    }

    /// <param name="done">Gets the answer, null if none is needed.</param>
    public static void Send(Edit edit, Action<EditResult> done)
    {
        // The host treats what is built like this player's editor would, so it has to know its state first
        SharedWorld.ShareState();
        var id = 0;
        if (done != null)
        {
            id = ++last;
            Asked[id] = done;
            AskedAt[id] = frame;
        }

        Channel.SendToHost(MessageKind.Edit, writer =>
        {
            writer.WriteNumber(id);
            writer.Write((byte)Kinds.FindIndex(kind => kind.Type == edit.GetType()));
            edit.Write(writer);
        });
    }

    /// <summary>On the host: makes a guest's edit, and answers.</summary>
    public static void Receive(Peer peer, BinaryReader reader)
    {
        var id = reader.ReadNumber();
        var kind = reader.ReadByte();
        if (kind >= Kinds.Count)
            throw new InvalidDataException($"Unknown edit {kind}");

        var edit = Kinds[kind].Create();
        if (!peer.State.EditorOpen && edit is not StrokeEdit)
        {
            Reply(peer.Id, id, EditResult.Failed("The editor is closed"));
            return;
        }

        // The paint tool's preview isn't the blocks' own paint
        PaintTool.RestorePreview();
        UndoHistory.TurnTo(peer.Id);
        using (Acting.As(peer.Id))
        {
            try
            {
                edit.Read(reader);
                edit.Run(result => Reply(peer.Id, id, result));
            }
            catch (Exception e)
            {
                MyLog.Default.WriteLine($"{Plugin.Name}: {edit.GetType().Name} of {peer.Name} failed: {e}");
                Reply(peer.Id, id, EditResult.Failed("The host could not make the edit"));
            }

            GridSync.Flush();
        }
    }

    private static void Reply(ulong player, int id, EditResult result)
    {
        GridSync.Flush();
        if (id == 0)
            return;

        Channel.SendTo(player, MessageKind.EditResult, writer =>
        {
            writer.WriteNumber(id);
            writer.Write(result.Ok);
            writer.WriteText(result.Message);
            writer.WriteNumber(result.Count);
            writer.WriteNumber(result.Symmetric);
            writer.WriteNumber(result.Skipped);
            writer.Write(result.Blocks != null);
            if (result.Blocks != null)
                BlockSet.Of(result.Blocks).Write(writer);
        });
    }

    public static void ReceiveResult(BinaryReader reader)
    {
        var id = reader.ReadNumber();
        if (!Asked.TryGetValue(id, out var done))
            return;

        Asked.Remove(id);
        AskedAt.Remove(id);
        var result = new EditResult
        {
            Ok = reader.ReadBoolean(),
            Message = reader.ReadText(),
            Count = reader.ReadNumber(),
            Symmetric = reader.ReadNumber(),
            Skipped = reader.ReadNumber(),
        };
        var answer = new Answer { Done = done, Result = result, Blocks = reader.ReadBoolean() ? BlockSet.Read(reader) : null };
        if (!Deliver(answer))
            Answers.Add(answer);
    }

    /// <summary>Once per frame: hands over answers whose blocks have come, and gives up on what isn't answered.</summary>
    public static void Update()
    {
        frame++;
        Answers.RemoveAll(Deliver);
        foreach (var id in AskedAt.Where(pair => frame - pair.Value > AnswerFrames).Select(pair => pair.Key).ToList())
        {
            var done = Asked[id];
            Asked.Remove(id);
            AskedAt.Remove(id);
            done(EditResult.Failed("The host didn't answer"));
        }
    }

    private static bool Deliver(Answer answer)
    {
        if (answer.Blocks != null)
        {
            var found = answer.Blocks.Find();
            if (found.Count < answer.Blocks.Count && answer.Frames++ < BlocksFrames)
                return false;
            answer.Result.Blocks = found;
        }

        answer.Done(answer.Result);
        return true;
    }
}
