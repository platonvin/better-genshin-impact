# DialogueSkipper

Tiny English Genshin dialogue skipper. Pixel-watch plus simulated input only:
no injection, no memory reads, no OCR, no neural models.

What it does:

- Advances regular dialogue with background SPACE.
- Clicks choice screens by template: the yellow priority mark first,
  otherwise the TOPMOST (first) choice bubble. There is no text reading,
  so on any choice the first option is always picked.
- Auto-stops when the dialogue is done and prints a message; press F10 to re-arm.

## Hotkeys

- F10: start / pause (also re-arms after an auto-stop).
- F12: exit.
- Hold Alt (anywhere): suspend while held.

The keys are registered globally, so they work while the game has focus.
If registration fails (already taken), the console falls back to local keys.

## Done detection (combined, language-independent)

One stuck-true signal must never mean SPACE forever, so stopping needs ALL
THREE signals absent for 10 consecutive ticks (~2 s at the 200 ms cadence):

1. Talk gate: `disabled_ui` template in `rect(0,0,cw/3,ch/8)`.
2. Choice presence: `icon_exclamation` OR `icon_option` in
   `rect(cw/2,ch/12,cw-cw/2-cw/6,ch-ch/12-10)`.
3. Advance triangle: bottom-center HSV yellow/blue contour test
   (`rect(W/2-15s,H-100s,30s,80s)`), present during line-by-line dialogue
   and gone the instant the dialogue UI closes.

Backstop: if 150 acts go out with a byte-identical talk-region hash, the
dialogue is latched (not advancing) and the loop stops with a message.

## Foreground discipline

Every tick verifies the Genshin window (YuanShen / GenshinImpact) owns the
foreground. Ticks without it are skipped entirely: option clicks are
foreground mouse clicks, and a click that cannot land must never fire.
Background SPACE would still reach the game, but a tick that cannot click
does not act at all.

## 16:10 / 16:9 notes

All geometry is relative to the capture size with Min-scale
(`Min(cw/1920, ch/1080)`), identical at 1080p: 1920x1080, 1920x1200 and
2560x1600 match templates unscaled; smaller windows scale templates down.
The triangle crop is bottom-anchored so taller 16:10 frames still hit it.

## Build and run

Run as admin: the game runs elevated, otherwise simulated input is ignored.

```powershell
dotnet build DialogueSkipper/DialogueSkipper.csproj -c Debug --nologo -clp:ErrorsOnly
.\DialogueSkipper\bin\Debug\net10.0-windows10.0.22621.0\win-x64\DialogueSkipper.exe
```

`Assets/*.png` (3 templates) ship next to the exe via the project file.
The project is intentionally NOT in `BetterGenshinImpact.sln`.

## Disclaimers

- "First option always": by design. Do not use it where the choice matters
  (paid / missable / story-branching dialogue).
- Ban risk in one line: automation breaches the Genshin ToS; this is
  pixel-only simulated input with no hooks or reads, but use it at your
  own discretion.
