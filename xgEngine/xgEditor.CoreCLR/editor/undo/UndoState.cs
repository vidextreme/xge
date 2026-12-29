// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The undo state of a file being edited: its content as JSON and its tags (IUndoDraft.CaptureUndo and RestoreUndo).
    internal static class UndoState
    {
        // content must be JSON.
        public static string Write(string content, TagDraft? tags = null) =>
            $"{{\"{UndoLabels.ContentKey}\":{content}" + (tags is null ? "}" : $",\"{UndoLabels.TagsKey}\":{tags.CaptureUndo()}}}");

        // Puts the tags back and returns the content.
        public static JsonObject Read(string state, TagDraft? tags = null)
        {
            JsonObject root = JsonNode.Parse(state)!.AsObject();
            tags?.RestoreUndo(root[UndoLabels.TagsKey]!.AsObject());
            return root[UndoLabels.ContentKey]!.AsObject();
        }

        public static JsonObject Content(string state) => JsonNode.Parse(state)!.AsObject()[UndoLabels.ContentKey]!.AsObject();

        // Whether both states have the same content, so only the tags differ.
        public static bool SameContent(string before, string after) => JsonNode.DeepEquals(Content(before), Content(after));
    }
}
