# BrutalForge for Windows x64

Download and run the `win-x64-setup.exe` installer. Open **BrutalForge Editor** from the Start menu. For a portable install, extract the `win-x64` ZIP and open **BrutalForge.Editor.exe**.

Use **Check for Updates** on the launcher or under **Help** to find a newer GitHub installer. Run the downloaded installer to update the Start menu shortcut. Installed versions keep their own SDK directories so older game solutions keep building. Games created by the installed editor default to the shared `Games` folder under the installation directory.

To create a C# game, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The editor ZIP includes the compiled Windows x64 SDK. The separate source ZIP is optional for engine development.

Enter a game name and click **Create Game**. The editor builds the starter game and opens it. Click **Open IDE** in the top toolbar to open the generated solution using your Source IDE preference.

Use **Open Existing** to open an existing `game.project.json`. Use **Project > Package Manager** to install plugins. Restart the editor after installing a plugin with editor extensions.
