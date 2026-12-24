# DS4 Battery

Shows the charge level of a DualShock 4 (PS4) controller in the Windows system tray. That's all it does.

No DS4Windows needed, no installer, no network access. One 16 KB program that uses about 22 MB of memory and next to no CPU.

![Tray icons at different charge levels, on dark and light taskbars](docs/icons.png)

The icon shows the charge as a number, with a bar under it: green, yellow or red by level, blue while charging. `!` means the controller reports a charging problem, and a grey dash means there's no reading. Hover over the icon to see why.

## Install

1. Download `DS4Battery.exe` from the [latest release](../../releases/latest) and put it in a folder where it can stay.
2. Run it. Windows hides new tray icons behind the **^** arrow; drag the icon onto the taskbar to keep it visible.
3. To start it automatically, right-click the icon and tick **Start with Windows**.

The program isn't signed, so Windows may warn about an unknown publisher. If you'd rather not trust a download, build it yourself. It takes a few seconds and needs nothing installed.

To remove it, untick **Start with Windows**, choose **Exit** and delete the file.

## Build

Run `build.bat`. It uses the C# compiler that comes with Windows 10. All the code is in [`DS4Battery.cs`](DS4Battery.cs).

## Good to know

- **The controller only reports 10% steps.** The app shows the middle of the step, so `85` means 80-89%.
- **It checks every 30 seconds**, and shortly after a controller is connected or disconnected.
- **It shows one controller.** With several connected, you see the first one that can be read.
- **DS4Windows' exclusive mode** locks other programs out of the controller. The icon then shows a dash, and hovering says "locked by another app".
- **Bluetooth:** a DS4 doesn't send its battery level until something asks for its full reports, so the app does that if nothing else has. DS4Windows and Steam do the same. A game that reads the controller directly, without either of them, may stop responding to it until you reconnect the controller.

## What's been tested

| | |
|---|---|
| Original DS4 (`054C:05C4`), USB and Bluetooth, Windows 10, with Steam running | Works |
| Newer DS4 (`054C:09CC`) | Should work, untested |
| Sony USB wireless adapter (`054C:0BA0`) | Should work, untested |
| Alongside DS4Windows | Should work, untested |
| Windows 11 | Should work, untested |

## Credits

**Claude, Anthropic's AI, did literally all of the coding.** I had the idea, asked for it, and plugged in the controller for testing.

The meaning of the battery data comes from Sony's Linux driver, [`hid-playstation.c`](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-playstation.c), and the Bluetooth details from the [PS4 Developer wiki](https://www.psdevwiki.com/ps4/DS4-BT).

Not affiliated with Sony.

## License

[MIT](LICENSE)
