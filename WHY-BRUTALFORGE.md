# Why build with BrutalForge?

BrutalForge is a C# game engine and editor built around a practical idea: the tools
should help you spend more time making your game and less time fighting your workflow.
It is not a claim of complete Unity feature parity. It is an alternative for developers
who value a focused, inspectable engine and control over their project.

## Spend less time sorting through noise

**Ever run the game and find the console buried under messages from systems you are not
working on?** BrutalForge's debug filters let you switch registered debug-log categories
on or off, so you can focus on the output that matters to the issue you are investigating.
The editor console also supports collapsing duplicate messages and clearing on Play.

## Work with more than one prefab

**Ever wanted to inspect or edit two prefabs side by side?** Open a prefab in its own
window and keep it available while you work in another. This makes comparing setups and
moving between related assets less disruptive than repeatedly closing and reopening the
same document.

## Choose when code recompiles

**Ever had a code change interrupt a play session at the wrong time?** Compilation
behavior is configurable. By default, BrutalForge watches C# files in the player project
and its project references, then compiles after you return focus to the editor. You can
instead compile when a watched file changes, even while the editor stays focused, or
turn automatic compilation off and compile manually.

When you compile during Play, the current game process is stopped, rebuilt, and restarted.
That gives you a fresh run with your code changes, but resets gameplay state; it does not
preserve the current playthrough. Manual compilation is also available from the editor.

## Build the game before the visuals

**Want to prove the gameplay before you have finished the art?** Start with the generated
game template and build your rules and behavior in C#. The engine and editor are separate
from the game project, and the player does not need to reference the editor. You can
develop the game foundation first and connect authored scenes, prefabs, models, UI, and
other content as it becomes available.

## Keep the engine, editor, and game decoupled

The shared runtime does not depend on the editor or on *You're Here Again*. The editor
works with game projects through shared runtime contracts and an optional project preview
extension. This separation helps keep game-specific rules in the game and reusable systems
in the engine.

## Make and inspect changes in context

BrutalForge's editor includes a hierarchy, inspector, content browser, scene and UI editing,
and Play controls. During Play, you can inspect the running scene and apply supported
inspector edits; stopping Play discards those runtime edits and restores the authored scene.
Prefab and hierarchy workflows include creating prefabs from scene objects, editing
hierarchy relationships, and Undo/Redo for supported operations.

The editor also includes animation timeline tools for previewing and editing supported
transform tracks, along with scene and UI canvas manipulation tools. These workflows are
part of the project rather than a requirement to launch the game player.

## Start a separate game project

Create a game from the supplied template through the Rider integration or command line.
It creates separate Game, Player, and Editor projects, with a working native scene to build
on. The generated editor uses the shared editor rather than copying its implementation
into each game.

## Know what you are adopting

BrutalForge is an actively developed engine, not a drop-in replacement with every Unity
feature or package. Some general-purpose authoring and runtime features are still in
development, and project-specific behavior may need to be implemented in your game. The
benefit is a focused foundation whose runtime/editor boundary and project code are yours
to understand and extend.

See the [project overview](README.md) for setup, project structure, workflows, and current
limitations.
