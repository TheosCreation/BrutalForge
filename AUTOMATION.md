# Automation and clip recording

A player started with `--automation [port]` (or `BRUTALFORGE_AUTOMATION=port`) takes its input from scripted commands
instead of the keyboard and mouse, draws a fake cursor, and can record itself to video. Use it to make trailer and social
clips without hand-recording, and for repeatable gameplay checks.

The default port is 47100. Only processes on this machine can connect. Do not ship a build that enables it.

## Running

```powershell
dotnet .build/bin/YoureHereAgain.Player/AttackValidation/net10.0/YoureHereAgain.dll --map <level.json> --automation 47100
tools/Send-Automation.ps1 '{"cmd":"state"}'
tools/Send-Automation.ps1 -Script clip.jsonl      # one command per line; // and # lines are comments
```

`Send-Automation.ps1` prints each reply as one JSON line, `{"id":1,"ok":true,"result":...}`, and stops at the first failure.
Commands on one connection run in order. Add `"async": true` to start a command and move on at once; its reply comes when it
finishes. Add `"timeout": seconds` to change the 300-second limit.

## Commands

Positions are framebuffer pixels, the same coordinates as screenshots. Keys are GLFW names (`Space`, `LeftShift`, `F5`),
single letters or digits, or aliases (`ctrl`, `shift`, `alt`, `esc`, `del`). Combos join with `+` (`ctrl+s`). Mouse
buttons are `left`, `right`, `middle` or `mouse1`..`mouse8`.

| Command | Arguments | Does |
| --- | --- | --- |
| `help` | | Lists every command with its description, including host and game commands |
| `state` | | Time, frame, cursor, framebuffer, pointer capture, recording |
| `wait` | `seconds` or `frames` | Waits |
| `key` | `key`, `down` | Presses or releases and keeps it that way |
| `tap` / `hold` | `key`, `seconds`, `count` | Presses then releases (held for at least two frames) |
| `move` | `x`, `y`, `seconds` | Glides the cursor along a slight arc with eased speed |
| `click` | `x`, `y`, `button`, `count`, `modifiers` | Glides there when given, then clicks |
| `drag` | `fromX`, `fromY`, `x`, `y`, `button`, `seconds`, `modifiers` | Press, glide, release |
| `scroll` | `amount`, `seconds` | Wheel notches |
| `look` | `dx`, `dy`, `seconds` | Raw mouse movement for first-person look, eased over the time |
| `type` | `text`, `cps` | Types text; `\n` presses Enter |
| `cursor` | `visible` | Shows or hides the fake cursor |
| `release` | | Releases everything |
| `sequence` | `steps` | Runs a list of commands in order |
| `together` | `steps` | Runs commands at the same time, for example `hold W` with `look` |

The player adds:

| Command | Arguments | Does |
| --- | --- | --- |
| `screenshot` | `path` | Saves the next frame as PNG |
| `record` | `path`, `fps` (60), `quality` (CRF 18), `realtime` | Records to .mp4 through ffmpeg |
| `stop_recording` | | Finishes the file and reports frames and length |
| `window` | `width`, `height`, `x`, `y` | Resizes the window, for example 1080x1920 for vertical clips |
| `frame_time` | `seconds` | Fixes the frame time; omit to return to real time |
| `quit` | | Closes the player |
| `action` | `name`, `binding`, `seconds` or `down` | Presses an input action by name (survives rebinding) |
| `actions` | | Lists input actions and their bindings |

## Recording

`record` copies each presented frame back from the GPU in order and pipes it to ffmpeg (on PATH, or `BRUTALFORGE_FFMPEG`).
While recording, every frame lasts exactly 1/fps of game time, so the video plays at real speed and timing is repeatable
even when frames draw slowly. Pass `"realtime": true` to keep wall-clock frame times instead.

Sound: under automation the OpenAL device renders offline (`AudioCapture`), mixing exactly one frame's worth of 48 kHz
stereo per frame, so it stays in step with the fixed-time video. The recorder writes it beside the video and muxes AAC
into the .mp4 on `stop_recording`. Nothing plays through the speakers meanwhile; start with `--live-audio` to hear the
game instead (recordings are then silent). Underwater and other EFX environment effects are not applied offline.

The fake cursor is drawn into the frame (`AutomationCursor`). It dips while a button is held and shows a ring on each click.
It hides while the game has captured the pointer.

## Extending

Hosts and games add commands with `AutomationDriver.Register(name, description, handler)`. The handler returns an
`AutomationStep`: `AutomationStep.Done(result)`, `AutomationStep.Until(condition, result)`, or `AutomationStep.Run(...)`
for an iterator that yields once per frame. `AutomationDriver.Active` is the process's driver, or null.

Code: `Engine/BrutalForge.Runtime/Automation`. The player wires it in `PlayerHost` and `PlayerConnection`. The driver
produces the same `PlayerInputSnapshot` the editor forwards to a hosted player.
