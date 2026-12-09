using System.Collections;
using System.Text.Json.Nodes;

namespace BrutalForge.Runtime.Automation;

/// <summary>
/// Work an automation command does over one or more frames. The driver updates a step once per frame, after reading the
/// frame's time, until it reports that it has finished; its <see cref="Result"/> is then sent back to the client.
/// </summary>
public abstract class AutomationStep
{
    /// <summary>What the client receives when the step finishes.</summary>
    public JsonNode? Result
    {
        get; protected set;
    }

    /// <summary>Advances the step by one frame; true when it has finished.</summary>
    public abstract bool Update(AutomationDriver driver);

    /// <summary>A step that finishes at once with <paramref name="result"/>.</summary>
    public static AutomationStep Done(JsonNode? result = null) => new DoneStep(result);

    /// <summary>A step that finishes on the first frame <paramref name="finished"/> returns true.</summary>
    public static AutomationStep Until(Func<bool> finished, Func<JsonNode?>? result = null) => new UntilStep(finished, result);

    /// <summary>
    /// A step written as an iterator. <c>yield return null</c> waits for the next frame; yielding another
    /// <see cref="AutomationStep"/> runs it to completion first. The body receives a callback that sets the result.
    /// </summary>
    public static AutomationStep Run(Func<Action<JsonNode?>, IEnumerable> body) => new RoutineStep(body);

    private sealed class DoneStep : AutomationStep
    {
        public DoneStep(JsonNode? result) => Result = result;
        public override bool Update(AutomationDriver driver) => true;
    }

    private sealed class UntilStep(Func<bool> finished, Func<JsonNode?>? result) : AutomationStep
    {
        public override bool Update(AutomationDriver driver)
        {
            if (!finished())
                return false;
            Result = result?.Invoke();
            return true;
        }
    }

    private sealed class RoutineStep(Func<Action<JsonNode?>, IEnumerable> body) : AutomationStep
    {
        private IEnumerator? routine;
        private AutomationStep? nested;

        public override bool Update(AutomationDriver driver)
        {
            routine ??= body(value => Result = value).GetEnumerator();
            while (true)
            {
                if (nested != null)
                {
                    if (!nested.Update(driver))
                        return false;
                    nested = null;
                }
                if (!routine.MoveNext())
                    return true;
                if (routine.Current is AutomationStep step)
                {
                    nested = step;
                    continue;
                }
                return false;
            }
        }
    }
}
