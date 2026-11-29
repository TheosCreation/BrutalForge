using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Animation;

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct AnimatorMotion(string Name, float Duration, float Speed)
{
    public float PlaybackDuration => Duration / Speed;
    public float SampleTime(float playbackTime) => playbackTime * Speed;
}

/// <summary>Resolves a named state motion through animator layers, nested state machines, and clip overrides.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.AnimatorMotionResolver.html">Open in Script Reference</seealso>.</remarks>
public static class AnimatorMotionResolver
{
    public static bool TryResolve(GameAssetCatalog assets, string controllerId, string stateName, out AnimatorMotion motion)
        => Resolve(assets, controllerId, stateName, false, out motion);

    /// <summary>Resolves the motion targeted by a true boolean condition in an imported animator.</summary>
    public static bool TryResolveBooleanMotion(GameAssetCatalog assets, string controllerId, string parameter, out AnimatorMotion motion)
        => Resolve(assets, controllerId, parameter, true, out motion);

    private static bool Resolve(GameAssetCatalog assets, string controllerId, string stateName, bool boolean, out AnimatorMotion motion)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(controllerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateName);
        motion = default;

        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        var controllerChain = new HashSet<string>(StringComparer.Ordinal);
        var baseId = controllerId;
        while (assets.Assets.TryGetValue(baseId, out var controllerAsset) && controllerAsset.Type.EndsWith("AnimatorOverrideController", StringComparison.Ordinal))
        {
            if (!controllerChain.Add(baseId))
                return false;
            var data = new GameComponentData(GameAssetCatalog.ReadDocument(assets.PathFor(baseId)));
            for (var i = 0; i < data.Integer("m_Clips.Array.size"); i++)
            {
                var original = data.Reference($"m_Clips.Array.data[{i}].m_OriginalClip");
                var replacement = data.Reference($"m_Clips.Array.data[{i}].m_OverrideClip");
                if (original.Length > 0 && replacement.Length > 0)
                    overrides.TryAdd(original, replacement);
            }
            baseId = data.Reference("m_Controller");
        }
        if (!controllerChain.Add(baseId) || !assets.Assets.TryGetValue(baseId, out var baseAsset))
            return false;

        var root = GameAssetCatalog.ReadDocument(assets.Resolve(baseAsset.Path));
        if (root.Name == "animationController")
        {
            foreach (var state in root.Child("states")?.Children("state") ?? [])
            {
                if (!string.Equals((string?)state.Property("name"), stateName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var clipId = (string?)state.Property("clip") ?? "";
                var speed = (float?)state.Property("speed") ?? 1;
                if (TryResolveClip(assets, overrides, clipId, speed, out motion))
                    return true;
            }
            return false;
        }

        var fields = new GameComponentData(root);
        var visitedMachines = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in Enumerable.Range(0, fields.Integer("m_AnimatorLayers.Array.size")))
            if (VisitMachine(fields.Reference($"m_AnimatorLayers.Array.data[{layer}].m_StateMachine"), assets, overrides, stateName, visitedMachines, boolean, out motion))
                return true;
        return false;
    }

    private static bool VisitMachine(string machineId, GameAssetCatalog assets, Dictionary<string, string> overrides, string stateName,
        HashSet<string> visitedMachines, bool boolean, out AnimatorMotion motion)
    {
        motion = default;
        if (!visitedMachines.Add(machineId) || !assets.Assets.ContainsKey(machineId))
            return false;
        var machine = new GameComponentData(GameAssetCatalog.ReadDocument(assets.PathFor(machineId)));
        bool Transition(string id, out AnimatorMotion selected)
        {
            selected = default;
            if (!assets.Assets.ContainsKey(id)) return false;
            var transition = new GameComponentData(GameAssetCatalog.ReadDocument(assets.PathFor(id)));
            if (transition.Boolean("m_Mute") || transition.Boolean("m_IsExit")) return false;
            var enabled = Enumerable.Range(0, transition.Integer("m_Conditions.Array.size")).Any(i =>
                transition.Text($"m_Conditions.Array.data[{i}].m_ConditionEvent") == stateName &&
                transition.Integer($"m_Conditions.Array.data[{i}].m_ConditionMode") == 1);
            var target = transition.Reference("m_DstState");
            if (!enabled || !assets.Assets.ContainsKey(target)) return false;
            var state = new GameComponentData(GameAssetCatalog.ReadDocument(assets.PathFor(target)));
            return TryResolveClip(assets, overrides, state.Reference("m_Motion"), state.Number("m_Speed", 1), out selected);
        }
        if (boolean)
            for (var i = 0; i < machine.Integer("m_AnyStateTransitions.Array.size"); i++)
                if (Transition(machine.Reference($"m_AnyStateTransitions.Array.data[{i}]"), out motion)) return true;
        for (var i = 0; i < machine.Integer("m_ChildStates.Array.size"); i++)
        {
            var stateId = machine.Reference($"m_ChildStates.Array.data[{i}].m_State");
            if (!assets.Assets.ContainsKey(stateId))
                continue;
            var state = new GameComponentData(GameAssetCatalog.ReadDocument(assets.PathFor(stateId)));
            if (boolean)
            {
                for (var j = 0; j < state.Integer("m_Transitions.Array.size"); j++)
                    if (Transition(state.Reference($"m_Transitions.Array.data[{j}]"), out motion)) return true;
                continue;
            }
            if (!string.Equals(state.Text("m_Name"), stateName, StringComparison.OrdinalIgnoreCase))
                continue;
            return TryResolveClip(assets, overrides, state.Reference("m_Motion"), state.Number("m_Speed", 1), out motion);
        }
        for (var i = 0; i < machine.Integer("m_ChildStateMachines.Array.size"); i++)
            if (VisitMachine(machine.Reference($"m_ChildStateMachines.Array.data[{i}].m_StateMachine"), assets, overrides, stateName, visitedMachines, boolean, out motion))
                return true;
        return false;
    }

    private static bool TryResolveClip(GameAssetCatalog assets, Dictionary<string, string> overrides, string clipId, float speed, out AnimatorMotion motion)
    {
        motion = default;
        if (!float.IsFinite(speed) || speed <= 0)
            return false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (overrides.TryGetValue(clipId, out var replacement) && replacement != clipId)
        {
            if (!visited.Add(clipId))
                return false;
            clipId = replacement;
        }
        if (!assets.Assets.TryGetValue(clipId, out var clipAsset) || clipAsset.Type != "Engine.AnimationClip")
            return false;
        var clip = GameAnimationClip.Load(assets.Resolve(clipAsset.Path));
        if (!float.IsFinite(clip.Duration) || clip.Duration <= 0)
            return false;
        motion = new(clip.Name, clip.Duration, speed);
        return true;
    }
}
