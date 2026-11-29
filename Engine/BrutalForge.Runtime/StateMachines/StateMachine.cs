using Brutal.Numerics;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.StateMachines;

/// <summary>State Machine Context.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.StateMachineContext.html">Open in Script Reference</seealso>.</remarks>
public sealed class StateMachineContext
{
    public float3 Position
    {
        get; set;
    }
    public float3 Target
    {
        get; set;
    }
    public int Stage
    {
        get; set;
    }
    public Func<bool>? HasLineOfSight
    {
        get; set;
    }
    public Dictionary<string, int> Integers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Func<GameComponentData, StateMachineContext, bool>> Conditions { get; } = new(StringComparer.Ordinal);
    public Action<string>? Diagnostic
    {
        get; set;
    }

    public bool Evaluate(GameComponentData condition)
    {
        if (Conditions.TryGetValue(condition.Type, out var evaluate))
            return evaluate(condition, this);
        switch (condition.Type)
        {
            case "StageConditionSO":
                return Compare(Stage, condition.Integer("stage"), condition.Integer("op"));
            case "MemoryIntCompareConditionSO":
                if (!Integers.TryGetValue(condition.Text("key"), out var value))
                {
                    Diagnostic?.Invoke("Missing state-machine memory key: " + condition.Text("key"));
                    return false;
                }
                return Compare(value, condition.Number("threshold"), condition.Integer("op"));
            case "AxisConditionSO":
                float3 delta = Target - Position;
                if (!condition.Boolean("useX"))
                    delta.X = 0;
                if (!condition.Boolean("useY"))
                    delta.Y = 0;
                if (!condition.Boolean("useZ"))
                    delta.Z = 0;
                return Compare(delta.Length(), condition.Number("threshold"), condition.Integer("op"));
            default:
                Diagnostic?.Invoke("No evaluator registered for state condition: " + condition.Type);
                return false;
        }
    }
    public static bool Compare(float actual, float expected, int comparison) => comparison switch
    {
        0 => actual < expected,
        1 => actual <= expected,
        2 => actual > expected,
        3 => actual >= expected,
        4 => actual == expected,
        5 => actual != expected,
        _ => throw new InvalidDataException("Unknown state-machine comparison: " + comparison)
    };
}

/// <summary>I State Behaviour.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.IStateBehaviour.html">Open in Script Reference</seealso>.</remarks>
public interface IStateBehaviour
{
    void Enter(StateMachine machine, StateMachineContext context)
    {
    }
    void Update(StateMachine machine, StateMachineContext context, float deltaTime)
    {
    }
    void Exit(StateMachine machine, StateMachineContext context)
    {
    }
}

// Graph data can be shared. Timers, memory, cooldowns and behaviours belong to each actor.
/// <summary>State Machine.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.StateMachine.html">Open in Script Reference</seealso>.</remarks>
public sealed class StateMachine
{
    private readonly Func<string, GameComponentData?> resolve;
    private readonly Dictionary<string, IStateBehaviour> behaviours = new(StringComparer.Ordinal);
    private readonly Dictionary<(string State, int Transition), float> cooldowns = [];
    private readonly Dictionary<string, string> lastChoices = new(StringComparer.Ordinal);
    private bool changing;
    private bool entered;
    private StateMachineAsset.Transition[] transitions;
    public string CurrentId
    {
        get; private set;
    }
    public GameComponentData Current
    {
        get; private set;
    }
    public float StateTime
    {
        get; private set;
    }
    public float Time
    {
        get; private set;
    }
    public StateMachineContext Context { get; } = new();
    public event Action<string, string>? StateChanged;
    public StateMachine(string initial, Func<string, GameComponentData?> resolve)
    {
        this.resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        CurrentId = initial;
        Current = resolve(initial) ?? throw new InvalidDataException("Missing initial state: " + initial);
        transitions = StateMachineAsset.Transitions(Current);
    }
    public void RegisterBehaviour(string stateType, IStateBehaviour behaviour) => behaviours[stateType] = behaviour;
    private void EnsureEntered()
    {
        if (entered)
            return;
        entered = true;
        behaviours.GetValueOrDefault(Current.Type)?.Enter(this, Context);
    }
    public void Step(float deltaTime)
    {
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        EnsureEntered();
        StateTime += deltaTime;
        Time += deltaTime;
        behaviours.GetValueOrDefault(Current.Type)?.Update(this, Context, deltaTime);
    }
    public bool ConditionsPass(IEnumerable<string> references)
    {
        foreach (var reference in references)
        {
            var condition = resolve(reference);
            if (condition == null)
            {
                Context.Diagnostic?.Invoke("Missing state condition: " + reference);
                return false;
            }
            if (!Context.Evaluate(condition))
                return false;
        }
        return true;
    }
    public bool Publish(int eventId)
    {
        EnsureEntered();
        if (changing || StateTime < Current.Number("minimumStateDuration"))
            return false;
        foreach (var transition in transitions)
        {
            var key = (CurrentId, transition.Index);
            if (transition.Event != eventId || Time - cooldowns.GetValueOrDefault(key, float.NegativeInfinity) < transition.Cooldown)
                continue;
            if (transition.RequireLineOfSight && Context.HasLineOfSight?.Invoke() != true || !ConditionsPass(transition.Conditions))
                continue;
            if (!ChangeState(transition.Target))
                continue;
            cooldowns[key] = Time;
            return true;
        }
        return false;
    }
    public bool ChangeState(string target)
    {
        if (changing)
            return false;
        var next = resolve(target);
        if (next == null)
        {
            Context.Diagnostic?.Invoke("Missing target state: " + target);
            return false;
        }
        var nextTransitions = StateMachineAsset.Transitions(next);
        EnsureEntered();
        changing = true;
        try
        {
            var previous = CurrentId;
            behaviours.GetValueOrDefault(Current.Type)?.Exit(this, Context);
            CurrentId = target;
            Current = next;
            transitions = nextTransitions;
            StateTime = 0;
            behaviours.GetValueOrDefault(Current.Type)?.Enter(this, Context);
            StateChanged?.Invoke(previous, target);
            return true;
        }
        finally { changing = false; }
    }
    public bool SelectCandidate(float sample)
    {
        if (!float.IsFinite(sample) || sample is < 0 or >= 1)
            throw new ArgumentOutOfRangeException(nameof(sample));
        if (changing || StateTime < Current.Number("minimumStateDuration"))
            return false;
        var options = new List<(string Target, float Weight)>();
        foreach (var candidate in StateMachineAsset.Candidates(Current))
        {
            if (candidate.Weight <= 0 || resolve(candidate.Target) == null || !ConditionsPass(candidate.Conditions))
                continue;
            options.Add((candidate.Target, candidate.Weight));
        }
        if (options.Count == 0)
            return false;
        var selector = CurrentId;
        if (Current.Boolean("avoidRepeat") && options.Any(option => option.Target != lastChoices.GetValueOrDefault(selector)))
            options.RemoveAll(option => option.Target == lastChoices.GetValueOrDefault(selector));
        var point = sample * options.Sum(option => (double)option.Weight);
        var chosen = options[^1].Target;
        foreach (var option in options)
        {
            point -= option.Weight;
            if (point < 0)
            {
                chosen = option.Target;
                break;
            }
        }
        if (!ChangeState(chosen))
            return false;
        lastChoices[selector] = chosen;
        return true;
    }
}
