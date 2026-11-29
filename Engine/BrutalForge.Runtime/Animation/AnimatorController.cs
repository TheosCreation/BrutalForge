using System.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
namespace BrutalForge.Runtime.Animation;

/// <summary>Animator Condition.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.AnimatorCondition.html">Open in Script Reference</seealso>.</remarks>
public sealed record AnimatorCondition(string Parameter, int Mode, float Threshold);
/// <summary>Animator Transition.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.AnimatorTransition.html">Open in Script Reference</seealso>.</remarks>
public sealed record AnimatorTransition(string Destination, bool Exit, bool HasExitTime, float ExitTime, float Duration, bool FixedDuration, float Offset, bool Self, bool Muted, bool Solo, AnimatorCondition[] Conditions);
/// <summary>Animator State.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.AnimatorState.html">Open in Script Reference</seealso>.</remarks>
public sealed record AnimatorState(string Id, string Name, string OriginalClip, GameAnimationClip? Clip, float Speed, string SpeedParameter, AnimatorTransition[] Transitions);
/// <summary>Animator Controller.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.AnimatorController.html">Open in Script Reference</seealso>.</remarks>
public sealed class AnimatorController
{
    public string BaseId { get; private init; } = "";
    public string DefaultState { get; private set; } = "";
    public Dictionary<string, AnimatorState> States { get; } = new(StringComparer.Ordinal);
    public List<AnimatorTransition> AnyState { get; } = [];
    public Dictionary<string, float> Defaults { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Triggers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> ParameterTypes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> ClipReferences { get; } = new(StringComparer.Ordinal);
    public static AnimatorController Load(GameAssetCatalog assets, string reference)
        => Load(assets, reference, id => GameAssetCatalog.ReadDocument(assets.PathFor(id)));

    // Editors can supply unsaved documents without writing temporary assets or changing the catalog.
    public static AnimatorController Load(GameAssetCatalog assets, string reference, Func<string, AssetNode> readDocument)
    {
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var chain = new HashSet<string>(StringComparer.Ordinal);
        AssetNode Read(string id) => readDocument(id);
        while (true)
        {
            if (!chain.Add(reference))
                throw new InvalidDataException("Animation override controller cycle.");
            if (!assets.Assets.TryGetValue(reference, out var asset))
                throw new InvalidDataException("Missing animation controller: " + reference);
            if (!asset.Type.EndsWith("AnimatorOverrideController", StringComparison.Ordinal))
                break;
            var data = new GameComponentData(Read(reference));
            for (var i = 0; i < data.Integer("m_Clips.Array.size"); i++)
            {
                var original = data.Reference($"m_Clips.Array.data[{i}].m_OriginalClip");
                var target = data.Reference($"m_Clips.Array.data[{i}].m_OverrideClip");
                if (original.Length > 0 && target.Length > 0)
                    replacements.TryAdd(original, target);
            }
            reference = data.Reference("m_Controller");
        }

        var result = new AnimatorController { BaseId = reference };
        var root = Read(reference);
        var fields = new GameComponentData(root);
        GameAnimationClip? Clip(string id)
        {
            var original = id;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (replacements.TryGetValue(id, out var next) && next != id)
            {
                if (!visited.Add(id))
                    throw new InvalidDataException("Animation clip override cycle.");
                id = next;
            }
            result.ClipReferences[original] = id;
            if (assets.Assets.TryGetValue(id, out var clip) && clip.Type == "Engine.AnimationClip")
                return GameAnimationClip.FromNode(Read(id));
            if (id.Length > 0 && File.Exists(assets.Resolve(id)))
                return GameAnimationClip.Load(assets.Resolve(id));
            if (id.Length > 0)
                throw new InvalidDataException("Missing animation clip: " + id);
            return null;
        }
        AnimatorTransition Transition(string id)
        {
            var f = new GameComponentData(Read(id));
            var conditions = Enumerable.Range(0, f.Integer("m_Conditions.Array.size")).Select(i =>
            {
                var p = $"m_Conditions.Array.data[{i}]";
                return new AnimatorCondition(f.Text(p + ".m_ConditionEvent"), f.Integer(p + ".m_ConditionMode", 1), f.Number(p + ".m_EventTreshold"));
            }).ToArray();
            return new(f.Reference("m_DstState"), f.Boolean("m_IsExit"), f.Boolean("m_HasExitTime"), f.Number("m_ExitTime", 1), Math.Max(0, f.Number("m_TransitionDuration")), f.Boolean("m_HasFixedDuration"), f.Number("m_TransitionOffset"), f.Boolean("m_CanTransitionToSelf", true), f.Boolean("m_Mute"), f.Boolean("m_Solo"), conditions);
        }
        var machines = new HashSet<string>(StringComparer.Ordinal);
        void Machine(string id)
        {
            if (!machines.Add(id))
                return;
            var f = new GameComponentData(Read(id));
            if (result.DefaultState.Length == 0)
                result.DefaultState = f.Reference("m_DefaultState");
            for (var i = 0; i < f.Integer("m_AnyStateTransitions.Array.size"); i++)
                result.AnyState.Add(Transition(f.Reference($"m_AnyStateTransitions.Array.data[{i}]")));
            for (var i = 0; i < f.Integer("m_ChildStates.Array.size"); i++)
            {
                var stateId = f.Reference($"m_ChildStates.Array.data[{i}].m_State");
                var state = new GameComponentData(Read(stateId));
                var motion = state.Reference("m_Motion");
                var transitions = Enumerable.Range(0, state.Integer("m_Transitions.Array.size")).Select(i => Transition(state.Reference($"m_Transitions.Array.data[{i}]"))).ToArray();
                result.States[stateId] = new(stateId, state.Text("m_Name"), motion, Clip(motion), Math.Max(0, state.Number("m_Speed", 1)), state.Boolean("m_SpeedParameterActive") ? state.Text("m_SpeedParameter") : "", transitions);
            }
            for (var i = 0; i < f.Integer("m_ChildStateMachines.Array.size"); i++)
                Machine(f.Reference($"m_ChildStateMachines.Array.data[{i}].m_StateMachine"));
        }
        var clipList = root.Children().Where(f => ((string?)f.Property("name"))?.StartsWith("clips[", StringComparison.Ordinal) == true)
            .Select(f => (string?)f.Property("ref") ?? "").Where(id => id.Length > 0).ToArray();
        if (root.Name != "animationController" && clipList.Length > 0 && fields.Integer("m_AnimatorLayers.Array.size") == 0)
        {
            // A plain clip list (e.g. the grapple arm's rig): one looping state per clip, starting in the first, as the game
            // plays such models by clip name.
            foreach (var id in clipList)
            {
                var animation = Clip(id);
                var name = animation?.Name is { Length: > 0 } clipName ? clipName : id;
                result.States[id] = new(id, name, id, animation, 1, "", []);
            }
            result.DefaultState = clipList[0];
        }
        else if (root.Name == "animationController")
        {
            foreach (var state in root.Child("states")?.Children("state") ?? [])
            {
                var name = (string?)state.Property("name") ?? "";
                var motion = (string?)state.Property("clip") ?? "";
                var transitions = (root.Child("transitions")?.Children("transition") ?? []).Where(t => (string?)t.Property("from") == name).Select(t =>
                {
                    var parameter = (string?)t.Property("condition") ?? "";
                    var value = (string?)t.Property("value") ?? "";
                    AnimatorCondition[] conditions = [];
                    if (parameter.Length > 0)
                    {
                        result.Defaults.TryAdd(parameter, 0);
                        result.ParameterTypes.TryAdd(parameter, value.Length == 0 ? 9 : bool.TryParse(value, out _) ? 4 : 1);
                        if (value.Length == 0)
                        {
                            result.Triggers.Add(parameter);
                            conditions = [new(parameter, 1, 0)];
                        }
                        else if (bool.TryParse(value, out var flag))
                            conditions = [new(parameter, flag ? 1 : 2, 0)];
                        else if (float.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var scalar) && float.IsFinite(scalar))
                            conditions = [new(parameter, 6, scalar)];
                        else
                            throw new InvalidDataException("Native controller conditions need a boolean or numeric value.");
                    }
                    return new AnimatorTransition((string?)t.Property("to") ?? "", false, parameter.Length == 0, 1, (float?)t.Property("duration") ?? 0, true, 0, true, false, false, conditions);
                }).ToArray();
                var animation = Clip(motion);
                if (animation != null && state.Property("loop") != null)
                    animation = animation with
                    {
                        Loop = (bool)state.Property("loop")!
                    };
                result.States[name] = new(name, name, motion, animation, (float?)state.Property("speed") ?? 1, "", transitions);
            }
            result.DefaultState = (string?)root.Property("defaultState") ?? "";
        }
        else
        {
            var layers = fields.Integer("m_AnimatorLayers.Array.size");
            if (layers != 1)
                throw new InvalidDataException("Weapon controllers require one base animation layer.");
            for (var i = 0; i < fields.Integer("m_AnimatorParameters.Array.size"); i++)
            {
                var p = $"m_AnimatorParameters.Array.data[{i}]";
                var name = fields.Text(p + ".m_Name");
                var type = fields.Integer(p + ".m_Type");
                result.Defaults[name] = type == 4 ? fields.Boolean(p + ".m_DefaultBool") ? 1 : 0 : type == 3 ? fields.Integer(p + ".m_DefaultInt") : fields.Number(p + ".m_DefaultFloat");
                if (type == 9)
                    result.Triggers.Add(name);
                result.ParameterTypes[name] = type;
            }
            Machine(fields.Reference("m_AnimatorLayers.Array.data[0].m_StateMachine"));
        }
        if (result.States.Values.Any(state => !float.IsFinite(state.Speed) || state.Speed < 0))
            throw new InvalidDataException("Animation state speed must be finite and nonnegative.");
        if (!result.States.ContainsKey(result.DefaultState))
            throw new InvalidDataException("Animation controller default state is missing.");
        foreach (var t in result.States.Values.SelectMany(s => s.Transitions).Concat(result.AnyState))
            if (!t.Exit && !result.States.ContainsKey(t.Destination))
                throw new InvalidDataException("Animation transition destination is missing: " + t.Destination);
        return result;
    }
}

/// <summary>Animator Playback.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.AnimatorPlayback.html">Open in Script Reference</seealso>.</remarks>
public sealed class AnimatorPlayback
{
    public AnimatorController Controller
    {
        get;
    }
    private readonly Dictionary<string, float> parameters;
    private readonly HashSet<string> triggers = new(StringComparer.Ordinal);
    public string StateId
    {
        get; private set;
    }
    public AnimatorState State => Controller.States[StateId];
    public float Time
    {
        get; private set;
    }
    public string? PreviousStateId
    {
        get; private set;
    }
    public float PreviousTime
    {
        get; private set;
    }
    public float Blend { get; private set; } = 1;
    private float blendSeconds, blendElapsed;
    public AnimatorPlayback(AnimatorController controller)
    {
        Controller = controller;
        StateId = controller.DefaultState;
        parameters = new(controller.Defaults, StringComparer.Ordinal);
    }
    public void SetFloat(string name, float value)
    {
        if (!float.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value));
        parameters[name] = value;
    }
    public void SetBool(string name, bool value) => parameters[name] = value ? 1 : 0;
    public void SetTrigger(string name)
    {
        if (Controller.Triggers.Contains(name))
            triggers.Add(name);
    }
    public void ResetTrigger(string name) => triggers.Remove(name);
    public float GetFloat(string name) => parameters.GetValueOrDefault(name);
    public bool IsTriggerSet(string name) => triggers.Contains(name);
    public void Play(string stateId)
    {
        if (!Controller.States.ContainsKey(stateId))
            throw new ArgumentException("Unknown animation state.", nameof(stateId));
        StateId = stateId;
        Time = 0;
        PreviousStateId = null;
        PreviousTime = 0;
        Blend = 1;
        blendSeconds = blendElapsed = 0;
    }
    private float Speed(AnimatorState state) => state.Speed * (state.SpeedParameter.Length > 0 ? parameters.GetValueOrDefault(state.SpeedParameter, 1) : 1);
    private bool Condition(AnimatorCondition condition)
    {
        var value = Controller.Triggers.Contains(condition.Parameter) ? triggers.Contains(condition.Parameter) ? 1 : 0 : parameters.GetValueOrDefault(condition.Parameter);
        return condition.Mode switch
        {
            1 => value != 0,
            2 => value == 0,
            3 => value > condition.Threshold,
            4 => value < condition.Threshold,
            6 => value == condition.Threshold,
            7 => value != condition.Threshold,
            _ => false
        };
    }
    private AnimatorTransition? Choose(IReadOnlyList<AnimatorTransition> choices, float before)
    {
        var solo = false;
        for (var i = 0; i < choices.Count; i++)
        if (!choices[i].Muted && choices[i].Solo)
        {
            solo = true;
            break;
        }
        for (var i = 0; i < choices.Count; i++)
        {
            var transition = choices[i];
            if (transition.Muted || solo && !transition.Solo || !transition.Self && transition.Destination == StateId)
                continue;
            var conditions = true;
            foreach (var condition in transition.Conditions)
            if (!Condition(condition))
            {
                conditions = false;
                break;
            }
            if (conditions && (!transition.HasExitTime || ExitReached(transition, before)))
                return transition;
        }
        return null;
    }
    private bool ExitReached(AnimatorTransition transition, float before)
    {
        var duration = Math.Max(.00001f, State.Clip?.Duration ?? 0);
        var normalized = Time / duration;
        var old = before / duration;
        var exit = transition.ExitTime;
        if (exit >= 1)
            return normalized >= exit;
        // As Unity: an exit time below 1 fires when the state's time crosses it (exit + n for any loop n), looping clip or
        // not. Exit time 0 is therefore the end of the first play, not the moment the state is entered.
        return MathF.Floor(old - exit) < MathF.Floor(normalized - exit);
    }
    public void Advance(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        var before = Time;
        Time += seconds * Speed(State);
        if (PreviousStateId is { } previous)
        {
            PreviousTime += seconds * Speed(Controller.States[previous]);
            blendElapsed += seconds;
            Blend = blendSeconds <= 0 ? 1 : Math.Clamp(blendElapsed / blendSeconds, 0, 1);
            if (Blend >= 1)
                PreviousStateId = null;
        }
        var selected = Choose(Controller.AnyState, before) ?? Choose(State.Transitions, before);
        if (selected == null)
            return;
        foreach (var c in selected.Conditions)
        if (Controller.Triggers.Contains(c.Parameter))
            triggers.Remove(c.Parameter);
        var destination = selected.Exit ? Controller.DefaultState : selected.Destination;
        var previousState = State;
        PreviousStateId = StateId;
        PreviousTime = Time;
        StateId = destination;
        Time = Math.Max(0, selected.Offset) * (State.Clip?.Duration ?? 0);
        blendSeconds = selected.FixedDuration ? selected.Duration : selected.Duration * (previousState.Clip?.Duration ?? 0);
        blendElapsed = 0;
        Blend = blendSeconds > 0 ? 0 : 1;
        if (Blend >= 1)
            PreviousStateId = null;
    }
}
