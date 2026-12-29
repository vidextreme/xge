// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private sealed class TestDraft(string name, string? state) : IUndoDraft
    {
        public string? State = state;

        public string UndoName => name;
        public string? CaptureUndo() => State == "broken" ? throw new InvalidOperationException("broken") : State;
        public void RestoreUndo(string state) => State = state;
    }

    private static void TestUndoDrafts()
    {
        TestDraft ice = new("Ice", "1"), rock = new("Rock", "2"), readOnly = new("Steel", null);
        UndoDraftSource source = new(d => d is TestDraft), one = new(d => ReferenceEquals(d, rock));
        List<(UndoScope Scope, string State)> Collect(UndoDraftSource from)
        {
            List<(UndoScope, string)> states = new();
            from.Collect(states, false);
            return states;
        }
        UndoDrafts.Add(ice);
        UndoDrafts.Add(ice);
        UndoDrafts.Add(rock);
        UndoDrafts.Add(readOnly);
        Check(Collect(source).Select(s => s.State).SequenceEqual(new[] { "1", "2" }), "each draft once, without the ones that can't be edited");
        Check(Collect(one).Count == 1 && Collect(one)[0].State == "2", "a filtered source sees its drafts only");
        UndoScope scope = Collect(source)[0].Scope;
        Check(scope == UndoDrafts.ScopeOf(ice) && scope.Kind == UndoScopeKind.Asset && scope.Display == "Asset: Ice", "a draft's scope");
        source.Restore(scope, "5");
        Check(ice.State == "5" && rock.State == "2", "restore reaches its own draft");

        Check(source.TakeSettled(scope) == "1" && source.TakeSettled(scope) is null, "a new draft starts from its state when it was added, and an edit isn't settled");
        ice.State = "7";
        UndoDrafts.Settle(ice);
        ice.State = "8";
        Check(source.TakeSettled(scope) == "7" && source.TakeSettled(scope) is null, "a reload settles once, with the state it left");

        ice.State = "broken";
        Check(Collect(source).Count == 1, "a draft that fails doesn't stop the others");
        UndoDrafts.Remove(ice);
        ice.State = "9";
        UndoDrafts.Settle(ice);
        Check(Collect(source).Count == 1 && source.TakeSettled(scope) is null, "a removed draft is gone");
        source.Restore(scope, "1");
        Check(ice.State == "9", "and isn't restored");
        UndoDrafts.Remove(rock);
        UndoDrafts.Remove(readOnly);

        string Label(string before, string after) => UndoLabels.Describe("Ice", before, after);
        Check(Label("""{"friction":1}""", """{"friction":2}""") == "Set Friction of Ice", "one value");
        Check(Label("""{"a":{"maxVoices":1}}""", """{"a":{"maxVoices":2}}""") == "Set Max Voices of Ice", "a nested value");
        Check(Label("""{"a":1,"b":1}""", """{"a":2,"b":2}""") == "Edit 2 Properties of Ice", "several values");
        Check(Label("""{"l":[{"x":1},{"x":2}]}""", """{"l":[{"x":1},{"x":3}]}""") == "Set X of Ice", "a value in a list");
        Check(Label("""{"list":[1]}""", """{"list":[1,2]}""") == "Set List of Ice", "a longer list");
        Check(Label("1", "2") == "Edit Ice" && Label("{", "{}") == "Edit Ice" && Label("{}", "{}") == "Edit Ice", "anything else");
        string Tags(string content, string tags) => "{\"content\":" + content + ",\"tags\":{\"\":" + tags + "}}";
        Check(Label(Tags("{}", "[]"), Tags("{}", """["cold"]""")) == "Add Tag cold to Ice", "a tag added");
        Check(Label(Tags("{}", """["cold","wet"]"""), Tags("{}", """["wet"]""")) == "Remove Tag cold from Ice", "a tag removed");
        Check(Label(Tags("""{"a":1}""", "[]"), Tags("""{"a":2}""", "[]")) == "Set A of Ice", "content with tags");
        Check(UndoLabels.Title("maxVoices") == "Max Voices" && UndoLabels.Title("ray_count") == "Ray Count" && UndoLabels.Title("useGPU") == "Use GPU", "titles");
    }
}
