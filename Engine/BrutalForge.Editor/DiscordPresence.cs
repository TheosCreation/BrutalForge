using BrutalForge.Runtime.Platform;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private DiscordPresence? editorDiscord;
    private string? editorDiscordId;
    private DateTime nextDiscordUpdate;
    private readonly long discordStarted = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private void UpdateDiscordPresence()
    {
        if (prefabMode || DateTime.UtcNow < nextDiscordUpdate)
            return;
        nextDiscordUpdate = DateTime.UtcNow.AddSeconds(1);
        var settings = playerSettings.Discord;
        var id = settings.ApplicationId.Trim();
        if (!settings.Enabled || !DiscordPresenceSettings.ValidApplicationId(id))
        {
            editorDiscord?.Dispose();
            editorDiscord = null;
            editorDiscordId = null;
            return;
        }
        if (editorDiscordId != id)
        {
            editorDiscord?.Dispose();
            editorDiscord = new(id);
            editorDiscordId = id;
        }
        var mode = play == null ? "Editing" : play.Paused ? "Paused" : "Playing";
        editorDiscord!.SetActivity(new($"Working on {project.Name}", $"{mode} · {document.Scene.Name}", StartedAt: discordStarted));
    }
}
