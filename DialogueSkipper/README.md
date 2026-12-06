# DialogueSkipper

Spams F while Genshin dialogue is on screen. One file (`Program.cs`), zero
packages, zero assets, zero config: pixel-watch plus simulated input only.

- Running the exe is the on-switch; closing the window (or Ctrl+C) is the off-switch.
- Every ~150 ms: game must be in the foreground, then one screenshot of the
  game window is checked for dialogue pixels (beige indicator or white choice
  bubble, fraction-based with tolerance, so 16:9 and 16:10 both work).
  White loading screens are waited out, not counted as "done".
- No detection, no press. Dialogue gone, pressing stops by itself.
- `DialogueSkipper.exe --shot` saves `dialogue-shot.bmp` through the real
  pipeline for debugging (run it with a dialogue open, send the BMP + values).

Run as admin: the game runs elevated, otherwise F is ignored.
Ban risk in one line: automation breaches the Genshin ToS; this is
pixel-only simulated input, but use it at your own discretion.
