using BrutalForge.Runtime.Input;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Displays an input action binding and starts capture when clicked.</summary>
public sealed class InputRebindingActionUi : UiComponent
{
    /// <summary>Whether the rebind button draws an outline, including in editor previews.</summary>
    [JsonSerialization]
    public bool Border = true;

    [JsonSerialization]
    public string ActionBinding = "action";

    [JsonSerialization]
    public string BindingIndexBinding = "bindingIndex";

    [JsonSerialization]
    public string LabelBinding = "label";

    public override void Draw(UiDrawContext context)
    {
        var input = context.Model.InputManager;
        var action = context.Model.Get(ActionBinding)?.ToString();
        if (input == null || string.IsNullOrWhiteSpace(action))
        {
            DrawPreview(context, context.Text);
            return;
        }

        var bindingIndex = context.Model.Get(BindingIndexBinding) is int index ? index : 0;
        var definition = input.Actions.FirstOrDefault(candidate => candidate.Name == action);
        if (definition == null)
            return;
        var profile = input.GetActionBindings(action);
        // Composite rows already render individual binding buttons in their keys repeater.
        if (context.Model.Lists.ContainsKey("keys"))
        {
            return;
        }
        var label = context.Model.Get(LabelBinding)?.ToString();
        if (input.IsRebinding && input.RebindingAction == action && input.RebindingBindingIndex == bindingIndex)
            label = input.RebindingControls.Count == 0 ? "Press a key, mouse button, wheel, or controller button"
                : string.Join(" / ", input.RebindingControls.Select(InputManager.ControlName));
        else if (string.IsNullOrWhiteSpace(label))
            label = bindingIndex >= 0 && bindingIndex < profile.Count
                ? string.Join(" / ", profile[bindingIndex].Select(InputManager.ControlName)) : "Unbound";

        var text = label ?? "Unbound";
        var deleteSize = Math.Min(24, context.Rect.Height * .4f);
        if (context.Interactive && context.Enabled && bindingIndex >= 0 && bindingIndex < profile.Count
            && context.Canvas.Button(context.Id + "/delete", "", context.Rect.X, context.Rect.Y,
                deleteSize, deleteSize, context.Font * .65f))
        {
            var remaining = profile.ToList();
            remaining.RemoveAt(bindingIndex);
            input.SetActionBindings(action, remaining);
            return;
        }
        // Draw the trash can geometrically so it works with fonts without icon glyphs.
        var iconX = context.Rect.X + deleteSize * .25f;
        var iconY = context.Rect.Y + deleteSize * .3f;
        context.Canvas.Outline(iconX, iconY, deleteSize * .5f, deleteSize * .55f, context.Color, 1);
        context.Canvas.Rect(iconX - deleteSize * .08f, iconY - deleteSize * .1f, deleteSize * .66f, 1, context.Color);
        context.Canvas.Rect(iconX + deleteSize * .15f, iconY - deleteSize * .2f, deleteSize * .2f, 1, context.Color);
        var clicked = false;
        if (context.Interactive && context.Enabled && bindingIndex >= 0 && bindingIndex <= profile.Count)
        {
            clicked = context.Canvas.Button(context.Id, text, context.Rect.X + deleteSize, context.Rect.Y, Math.Max(1, context.Rect.Width - deleteSize), context.Rect.Height,
                out var selected, context.Font, Border, textColor: context.Color, highlightAlpha: context.Opacity);
            context.ChildHighlighted = selected;
        }
        else
        {
            DrawPreview(context, text, deleteSize);
            return;
        }

        if (clicked)
        {
            context.Model.PlayUiAudio(context.Model.Get("buttonClickSound") as BrutalForge.Runtime.Assets.AudioClip, .55f);
            input.BeginRebinding(action, bindingIndex);
        }
    }

    private void DrawPreview(UiDrawContext context, string text, float leftInset = 0)
    {
        var x = context.Rect.X + leftInset;
        var width = Math.Max(1, context.Rect.Width - leftInset);
        if (Border)
        {
            context.Canvas.Outline(x, context.Rect.Y, width, context.Rect.Height, context.Color, 2);
        }
        context.Canvas.Text(text, x + width * .5f, context.Rect.Y + (context.Rect.Height - context.Font) * .5f,
            context.Font, context.Color, true, context.RichText);
    }
}
