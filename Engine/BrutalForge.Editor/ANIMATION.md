# Animation and Animator previews

Select an object with an `Engine.Animator` component, or one of its children, in the scene or prefab Hierarchy. The component Inspector offers **Open Animator** and **Edit Animation**. The Animation and Animation Controller windows also follow the selected Animator root by default. Disable **Follow Selection** to keep working on a particular object. **Use Selected** / **Use Selected Object** binds the current selection again.

The Animation clip picker shows the selected object's controller clips and overrides. Enable **All Clips** to choose another clip. Use Preview, Play, Pause, frame stepping, or the ruler to sample the pose. Edit keys in the dopesheet or curves view; use **Record** to capture transform edits from the Inspector or scene gizmo, including child transforms. **Save** saves the clip. Recording keys does not save the sampled pose into the scene or prefab.

In Animation Controller, choose **Preview Controller** to start from the default state. Change the temporary float, integer, boolean, and trigger parameters to exercise transitions. **Test State** and the live graph nodes jump directly to a state. The graph highlights the active state and its progress; a transition shows its source, destination, and blend progress. Use Pause, Step, Resume, Stop, and playback speed to inspect timing. **Edit Active Clip** opens the actual clip after override resolution.

**Restart Preview** applies unsaved controller, state, transition, and clip documents. Preview parameters are independent of authored defaults and are reset on restart. Graph and clip changes still need **Save** to persist.

Both previews sample a copy of the hierarchy. The viewport, transform Inspector, and scene gizmo display that copy; stopping preview or closing its window restores the authored pose. Starting a controller preview ends clip preview and recording. Sampling a clip ends controller preview. Editor previews are disabled during game playback and do not dispatch animation events or run gameplay components.

Current preview scope is position, quaternion/Euler rotation, and scale curves, including skinned mesh deformation, and the runtime controller evaluator's supported states, transitions, conditions, and overrides. Euler-animated bones retain Euler keys when recording rotation edits. Stopping preview restores the authored skin as well as its transforms. Imported controllers require one base layer. Blend trees, additional layers, material/object-reference tracks, and gameplay effects are not simulated by this preview.

The interaction reference is Unity's [Animator window](https://docs.unity.com/en-us/engine/6000.6/manual/animation-section/animation-mecanim/animation-animator-controller/animator-window) and [Animation window](https://docs.unity.com/en-us/engine/7000.0/manual/animation-section/animation-mecanim/animation-clips/animation-editor-guide).

Validation uses `--animation-preview-test`, `--animation-skin-preview-test`, `--animation-timeline-test`, `--prefab-skin-editing-test`, `--animator-controller-test`, `--animator-controller-ui-test`, and `--weapon-controllers-test` in the executable regression runner. Preview and UI checks require graphics support. The skin preview check compares actual revolver bone transforms and skinned vertices with runtime playback in scene and prefab hierarchies.
