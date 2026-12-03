# Changelog

## [1.0.5] - 2026-12-03

- New boot menu: dark theme with the CutefishOS logo, rounded entries with icons, a countdown bar and the Inter font. Windows is listed right below CutefishOS.
- Fixed apps such as Chromium starting in another language (right-to-left for Arabic) when the time zone pointed to another region: the installer now sets the session language like Cutefish's own installer does.
- After installing, the PC restarts directly instead of showing errors about unmounting or ejecting the live system's disk.

## [1.0.4] - 2026-12-03

- The final confirmation before erasing or shrinking is now a dialog inside the app (dark theme, Cancel by default, Esc to cancel) instead of a plain Windows message box. The close warning uses it too.
- Time zone is now picked from the list only.
- Fixed black text in the password fields.

## [1.0.3] - 2026-12-03

- Language and keyboard layout are now picked by name (for example "English (United States)", "English (US) + Arabic") instead of codes, with more choices.
- Both default to your Windows language and keyboard.
- Paired keyboard layouts switch with Alt+Shift in CutefishOS.

## [1.0.2] - 2026-12-03

- Fixed the extra left padding inside text fields, password fields and editable dropdowns.

## [1.0.1] - 2026-12-03

- New app icon, used for the exe, the taskbar and the sidebar logo.

## [1.0.0] - 2026-12-03

First release.

- Windows wizard (dark theme) that installs CutefishOS next to Windows without a USB stick:
  choose the ISO, a partition (erase it, or shrink it and keep its files), and your account.
- Dry run mode that checks everything and shows the plan without changing the disk.
- Copies the live system to a small FAT32 partition and boots it once through a one-time UEFI boot entry.
- Unattended installer inside the live system: formats the target as ext4, copies the system, creates
  the user, sets time zone, language, keyboard and swap, and installs GRUB with a Windows entry
  (Secure Boot capable through Debian's signed shim).
- If the install fails, the PC starts Windows as before and the log is kept on the setup partition.
  The wizard can re-run the installer on the partitions it made earlier.
- BitLocker on the Windows drive is suspended for 3 restarts so the boot change does not ask for the recovery key.

Known limitations:

- UEFI + GPT only (no legacy BIOS / MBR).
- Built and checked against `cutefish-1.0-nightly-20261202-1600-amd64.iso` (Debian 13 live-build).
  Other Debian live-build ISOs probably work but are untested.
- The executable is not code-signed, so Windows SmartScreen will warn when you first run it.
