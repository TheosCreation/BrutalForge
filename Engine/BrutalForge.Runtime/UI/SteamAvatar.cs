using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Draws a platform user's avatar from UI model bindings.</summary>
public sealed class SteamAvatarView : UiComponent
{
    [JsonSerialization] public string Binding = "";
    [JsonSerialization] public string UserBinding = "";

    public override void Draw(UiDrawContext context)
    {
        var avatar = ResolveAvatar(context.Model.Get(Binding));
        var user = context.Model.Get(UserBinding) is ulong steamId ? steamId : 0;
        context.Canvas.Avatar(user, avatar, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height);
    }

    internal static PlatformAvatar? ResolveAvatar(object? value) => value switch
    {
        PlatformAvatar avatar => avatar,
        Func<PlatformAvatar?> resolve => resolve(),
        _ => null
    };
}
