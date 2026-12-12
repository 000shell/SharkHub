# Attack Shark X11 HID notes

What SharkHub uses to talk to the mouse. Verified on one X11 unit (VID `0x1D57`) over the 2.4 GHz dongle.

## Interfaces

The mouse exposes several HID interfaces. SharkHub uses interface 2:

| Usage page | Use |
| --- | --- |
| `0x0B` | Commands. Feature reports of 134 bytes. |
| `0x0A` | Events from the mouse. 5 bytes: `[03, device, type, p1, p2]`. |

## Reports

| Report | Content |
| --- | --- |
| `0x04` | DPI stages and colors |
| `0x05` | LED effect, color, speed, brightness |
| `0x06` | Polling rate |
| `0x08` | Button map, 18 slots of 3 bytes |
| `0x09` | Onboard macro. **Not used.** Writing it froze one unit until a power cycle and a restore. |
| `0x0C` | Profile settings (sleep timers, debounce, angle snap, ripple) |
| `0xA0` | Read handshake |
| `0x10` | **Never write.** Reboots the mouse into its bootloader. |

After a write the mouse answers with event `0x50` as an acknowledgment. Some writes only finish after the mouse moves, which is why the UI can ask you to move it.

## Button events

A button set to action `0x13` (host event) sends event type `0x30`. `p1` is the slot number (left 1, right 2, middle 3, DPI 6, forward 7, back 8, wheel up 17, wheel down 18) and `p2` is `1` pressed, `0` released.

Host events replace the button's normal click. For left, right, middle and the side buttons SharkHub does not use them. It keeps the firmware action and watches the button through Raw Input instead, so the click still works.

## Credit

The report layout started from [HarukaYamamoto0/attack-shark-x11-driver](https://github.com/HarukaYamamoto0/attack-shark-x11-driver) (MIT), a Linux library for the same mouse, and was checked against the official software and the real device.
