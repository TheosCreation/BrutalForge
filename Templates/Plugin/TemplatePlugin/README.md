# TemplatePlugin

A BrutalForge plugin with a runtime assembly (`TemplatePlugin`) and an editor assembly
(`TemplatePlugin.Editor`). `plugin.json` names both and the runtime entry type.

Package it and add it to the editor's plugin catalog:

```powershell
./tools/Build-PluginPackage.ps1 -Plugin Plugins/PluginFolder/TemplatePlugin
# Install straight into a game while developing:
./tools/Build-PluginPackage.ps1 -Plugin Plugins/PluginFolder/TemplatePlugin -InstallProject Games/MyGame
```

Editor builds also package every plugin under `Plugins/` automatically (when the plugins repository is cloned there). Then enable it
in the editor under **Project > Package Manager**. See the Plugins section of the engine README.