using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UndertaleModLib.Models;

namespace UndertaleModLib.Qmd;

/// <summary>
/// Computes a stable fingerprint of a code entry's compiled bytecode. Reference chain offsets,
/// blob addresses and lengths are intentionally excluded so the hash is identical after a
/// data.win save/reload.
/// </summary>
public static class QmdBytecodeFingerprint
{
    public static string Compute(UndertaleData data, UndertaleCode code)
    {
        if (code is null)
            return "";

        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true))
        {
            HashSet<UndertaleCode> visiting = new();
            WriteCode(writer, data, code, visiting, 0);
            writer.Flush();
        }

        byte[] hash = SHA256.HashData(stream.ToArray());
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void WriteCode(BinaryWriter writer, UndertaleData data, UndertaleCode code,
        HashSet<UndertaleCode> visiting, int depth)
    {
        if (code is null || depth > 16 || !visiting.Add(code))
            return;

        WriteString(writer, code.Name?.Content);
        writer.Write(code.LocalsCount);
        writer.Write(code.ArgumentsCount);
        writer.Write(code.WeirdLocalFlag);

        UndertaleCodeLocals locals = null;
        try
        {
            locals = data?.CodeLocals?.For(code);
        }
        catch
        {
            // Local lookup is best-effort; code metadata and instructions still identify the entry.
        }
        if (locals?.Locals is not null)
        {
            writer.Write(locals.Locals.Count);
            foreach (UndertaleCodeLocals.LocalVar local in locals.Locals)
                WriteString(writer, local?.Name?.Content);
        }
        else
        {
            writer.Write(-1);
        }

        List<UndertaleInstruction> instructions = code.Instructions;
        writer.Write(instructions?.Count ?? 0);
        if (instructions is not null)
        {
            foreach (UndertaleInstruction instr in instructions)
            {
                if (instr is null)
                {
                    writer.Write((byte)0);
                    continue;
                }

                writer.Write((byte)instr.Kind);
                writer.Write((byte)instr.ComparisonKind);
                writer.Write((int)instr.Type1);
                writer.Write((int)instr.Type2);
                writer.Write((int)instr.TypeInst);
                writer.Write(instr.ArgumentsCount);
                writer.Write(instr.Extra);
                writer.Write(instr.SwapExtra);
                writer.Write(instr.ExtendedKind);
                writer.Write(instr.JumpOffset);
                writer.Write(instr.JumpOffsetPopenvExitMagic);
                writer.Write((byte)instr.ReferenceType);

                if (instr.ValueVariable is UndertaleVariable variable)
                {
                    writer.Write((byte)'V');
                    WriteString(writer, variable.Name?.Content);
                    writer.Write((int)variable.InstanceType);
                }
                else if (instr.ValueFunction is UndertaleFunction function)
                {
                    writer.Write((byte)'F');
                    WriteString(writer, function.Name?.Content);
                }
                else if (instr.ValueString is not null)
                {
                    writer.Write((byte)'S');
                    string content = instr.ValueString.Resource?.Content;
                    if (content is null)
                    {
                        writer.Write((byte)'#');
                        writer.Write(instr.ValueString.CachedId);
                    }
                    else
                    {
                        writer.Write((byte)'T');
                        WriteString(writer, content);
                    }
                }
                else
                {
                    writer.Write((byte)'N');
                    writer.Write(instr.ValueLong);
                    writer.Write(instr.IntArgument);
                }
            }
        }

        List<UndertaleCode> children = code.ChildEntries;
        int childCount = 0;
        if (children is not null)
        {
            foreach (UndertaleCode child in children)
            {
                if (child is not null && !ReferenceEquals(child, code))
                    childCount++;
            }
        }
        writer.Write(childCount);
        if (children is not null)
        {
            foreach (UndertaleCode child in children)
            {
                if (child is null || ReferenceEquals(child, code))
                    continue;
                WriteCode(writer, data, child, visiting, depth + 1);
            }
        }

        visiting.Remove(code);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        if (value is null)
        {
            writer.Write(false);
            return;
        }
        writer.Write(true);
        writer.Write(value);
    }
}
