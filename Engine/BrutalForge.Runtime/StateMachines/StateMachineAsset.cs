using System.Globalization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.StateMachines;

// A graph consists of ordinary, separately versioned state assets. Links use stable asset IDs.
/// <summary>State Machine Asset.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.StateMachineAsset.html">Open in Script Reference</seealso>.</remarks>
public static class StateMachineAsset
{
    /// <summary>Transition.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.Transition.html">Open in Script Reference</seealso>.</remarks>
    public sealed record Transition(int Index, int Event, string Target, float Cooldown, bool RequireLineOfSight, string[] Conditions);
    /// <summary>Candidate.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.Candidate.html">Open in Script Reference</seealso>.</remarks>
    public sealed record Candidate(int Index, string Target, float Weight, string[] Conditions);
    public static bool IsStateType(string type) => type.EndsWith("StateSO", StringComparison.Ordinal) || type.EndsWith("State", StringComparison.Ordinal);
    public static bool IsState(AssetNode xml) => IsStateType((string?)xml.Property("type") ?? "") && xml.Children("field").Any(f => (string?)f.Property("name") == "transitions.Array.size");
    public static Transition[] Transitions(GameComponentData state)
    {
        var count = state.Integer("transitions.Array.size");
        if (count is < 0 or > 4096)
            throw new InvalidDataException("A state must have 0..4096 transitions.");
        return Enumerable.Range(0, count).Select(index =>
        {
            var prefix = $"transitions.Array.data[{index}].";
            var conditions = state.Integer(prefix + "conditions.Array.size");
            if (conditions is < 0 or > 256)
                throw new InvalidDataException("A transition must have 0..256 conditions.");
            return new Transition(index, state.Integer(prefix + "eventID"), state.Reference(prefix + "targetState"), Math.Max(0, state.Number(prefix + "cooldown")), state.Boolean(prefix + "requireLineOfSight"),
                Enumerable.Range(0, conditions).Select(i => state.Reference(prefix + $"conditions.Array.data[{i}]")).ToArray());
        }).ToArray();
    }
    public static void Set(AssetNode state, string name, string value, string kind = "String", bool reference = false)
    {
        var field = state.Children("field").FirstOrDefault(f => (string?)f.Property("name") == name);
        if (field == null)
        {
            field = new AssetNode("field", new AssetProperty("name", name), new AssetProperty("kind", kind));
            state.Add(field);
        }
        if (reference)
        {
            field.Value = "";
            field.SetProperty("ref", value);
        }
        else
        {
            field.Property("ref")?.Remove();
            field.Value = value;
        }
    }
    public static int AddTransition(AssetNode state, string target, int eventId = 0)
    {
        var index = new GameComponentData(state).Integer("transitions.Array.size");
        if (index is < 0 or >= 4096)
            throw new InvalidDataException("The transition limit has been reached.");
        var prefix = $"transitions.Array.data[{index}].";
        Set(state, "transitions.Array.size", (index + 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
        Set(state, prefix + "eventID", eventId.ToString(CultureInfo.InvariantCulture), "Integer");
        Set(state, prefix + "targetState", target, "ObjectReference", true);
        Set(state, prefix + "cooldown", "0", "Float");
        Set(state, prefix + "requireLineOfSight", "false", "Boolean");
        Set(state, prefix + "conditions.Array.size", "0", "ArraySize");
        return index;
    }
    public static void RemoveTransition(AssetNode state, int index)
    {
        var count = new GameComponentData(state).Integer("transitions.Array.size");
        if (index < 0 || index >= count)
            throw new ArgumentOutOfRangeException(nameof(index));
        state.Children("field").Where(f => ((string?)f.Property("name"))?.StartsWith($"transitions.Array.data[{index}].", StringComparison.Ordinal) == true).Remove();
        for (var i = index + 1; i < count; i++)
        foreach (var field in state.Children("field").Where(f => ((string?)f.Property("name"))?.StartsWith($"transitions.Array.data[{i}].", StringComparison.Ordinal) == true))
            field.SetProperty("name", $"transitions.Array.data[{i - 1}]." + ((string)field.Property("name")!)[$"transitions.Array.data[{i}].".Length..]);
        Set(state, "transitions.Array.size", (count - 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
    }
    public static void AddCondition(AssetNode state, int transition, string reference)
    {
        var prefix = $"transitions.Array.data[{transition}].conditions.Array.";
        var count = new GameComponentData(state).Integer(prefix + "size");
        if (count is < 0 or >= 256)
            throw new InvalidDataException("The condition limit has been reached.");
        Set(state, prefix + $"data[{count}]", reference, "ObjectReference", true);
        Set(state, prefix + "size", (count + 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
    }
    public static void MoveTransition(AssetNode state, int index, int destination)
    {
        var count = new GameComponentData(state).Integer("transitions.Array.size");
        if (index < 0 || index >= count || destination < 0 || destination >= count)
            throw new ArgumentOutOfRangeException(nameof(destination));
        var first = $"transitions.Array.data[{index}].";
        var second = $"transitions.Array.data[{destination}].";
        foreach (var field in state.Children("field"))
        {
            var name = (string?)field.Property("name");
            if (name == null)
                continue;
            if (name.StartsWith(first, StringComparison.Ordinal))
                field.SetProperty("name", second + name[first.Length..]);
            else if (name.StartsWith(second, StringComparison.Ordinal))
                field.SetProperty("name", first + name[second.Length..]);
        }
    }
    public static void RemoveCondition(AssetNode state, int transition, int index)
    {
        var prefix = $"transitions.Array.data[{transition}].conditions.Array.";
        var count = new GameComponentData(state).Integer(prefix + "size");
        if (index < 0 || index >= count)
            throw new ArgumentOutOfRangeException(nameof(index));
        state.Children("field").Where(f => (string?)f.Property("name") == prefix + $"data[{index}]").Remove();
        for (var i = index + 1; i < count; i++)
            state.Children("field").First(f => (string?)f.Property("name") == prefix + $"data[{i}]").SetProperty("name", prefix + $"data[{i - 1}]");
        Set(state, prefix + "size", (count - 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
    }
    public static Candidate[] Candidates(GameComponentData state)
    {
        var count = state.Integer("candidates.Array.size");
        if (count is < 0 or > 4096)
            throw new InvalidDataException("Invalid state candidate count.");
        return Enumerable.Range(0, count).Select(index =>
        {
            var prefix = $"candidates.Array.data[{index}].";
            var conditions = state.Integer(prefix + "conditions.Array.size");
            if (conditions is < 0 or > 256)
                throw new InvalidDataException("Invalid candidate condition count.");
            return new Candidate(index, state.Reference(prefix + "state"), state.Number(prefix + "baseWeight", 1), Enumerable.Range(0, conditions).Select(i => state.Reference(prefix + $"conditions.Array.data[{i}]")).ToArray());
        }).ToArray();
    }
    public static void AddCandidate(AssetNode state, string target)
    {
        var count = new GameComponentData(state).Integer("candidates.Array.size");
        if (count is < 0 or >= 4096)
            throw new InvalidDataException("The candidate limit has been reached.");
        var prefix = $"candidates.Array.data[{count}].";
        Set(state, "candidates.Array.size", (count + 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
        Set(state, prefix + "state", target, "ObjectReference", true);
        Set(state, prefix + "baseWeight", "1", "Float");
        Set(state, prefix + "conditions.Array.size", "0", "ArraySize");
    }
    public static void RemoveCandidate(AssetNode state, int index) => RemoveArrayItem(state, "candidates.Array.", index);
    public static void AddCandidateCondition(AssetNode state, int candidate, string reference)
    {
        var prefix = $"candidates.Array.data[{candidate}].conditions.Array.";
        var count = new GameComponentData(state).Integer(prefix + "size");
        if (count is < 0 or >= 256)
            throw new InvalidDataException("The condition limit has been reached.");
        Set(state, prefix + $"data[{count}]", reference, "ObjectReference", true);
        Set(state, prefix + "size", (count + 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
    }
    public static void RemoveCandidateCondition(AssetNode state, int candidate, int index) => RemoveArrayItem(state, $"candidates.Array.data[{candidate}].conditions.Array.", index);
    private static void RemoveArrayItem(AssetNode state, string prefix, int index)
    {
        var count = new GameComponentData(state).Integer(prefix + "size");
        if (index < 0 || index >= count)
            throw new ArgumentOutOfRangeException(nameof(index));
        state.Children("field").Where(field => Matches((string?)field.Property("name"), index)).Remove();
        for (var i = index + 1; i < count; i++)
        foreach (var field in state.Children("field").Where(field => Matches((string?)field.Property("name"), i)))
        {
            var old = prefix + $"data[{i}]";
            field.SetProperty("name", prefix + $"data[{i - 1}]" + ((string)field.Property("name")!)[old.Length..]);
        }
        Set(state, prefix + "size", (count - 1).ToString(CultureInfo.InvariantCulture), "ArraySize");
        bool Matches(string? name, int position) => name == prefix + $"data[{position}]" || name?.StartsWith(prefix + $"data[{position}].", StringComparison.Ordinal) == true;
    }
}
