# CutefishOS Installer for Windows

Install [CutefishOS](https://github.com/cutefishos) next to Windows **from inside Windows, without a USB stick**.
Pick the `.iso`, pick a partition, create your account, restart, and the PC installs CutefishOS by itself.
After that a boot menu lets you choose CutefishOS or Windows each time the PC starts.

![Choose location](docs/screenshots/2-location.png)

---

> [!CAUTION]
> **Use at your own risk.** This tool deletes or shrinks partitions and changes how your PC boots.
> A mistake, a power cut or a disk fault during setup can cause **data loss** or leave the PC
> **unable to start Windows** until it is repaired.
>
> * **Back up everything you care about before you run it.**
> * Run the **Dry run** first and read the plan it shows.
> * This software comes with **no warranty of any kind** (see [LICENSE](LICENSE)). The authors are not
>   responsible for lost data, broken installations or any other damage.
> * This is an independent project. It is **not affiliated with or endorsed by** the CutefishOS project,
>   Debian or Microsoft.
> * The part that runs inside Linux has not yet been tested on many machines. Treat your first install
>   as a test, ideally on a PC where losing data would not matter.

---

## Download

Get `CutefishSetup.exe` from the [latest release](https://github.com/seif-rashad/CutefishOS-Installer/releases/latest).
To check the download, compare its hash with `SHA256SUMS.txt` from the same release:

```powershell
Get-FileHash .\CutefishSetup.exe -Algorithm SHA256
```

The exe is not code-signed, so Windows SmartScreen may say *"Windows protected your PC"*:
click **More info → Run anyway**. It asks for administrator rights because it partitions the disk.

You also need a CutefishOS ISO.

## Requirements

| | |
|---|---|
| Windows | 10 or 11, 64-bit |
| Firmware | **UEFI** with a **GPT** disk. Legacy BIOS / MBR is not supported |
| Secure Boot | On or off, both work |
| Space | A data partition (not the Windows drive) with at least ~16 GB, or free space to shrink one |
| ISO | A CutefishOS ISO based on Debian 13. Tested with `cutefish-1.0-nightly-20261202-1600-amd64.iso` |

## How to use it

1. Run `CutefishSetup.exe`.
2. **Choose image**: drop the `.iso` on the window or click to browse. It is checked straight away.
3. **Choose location**: pick a partition, then
   * **Erase & use all**: deletes that partition and everything on it, and uses all of it, or
   * **Shrink & keep files**: takes free space from it and keeps its files.

   The *Now / After setup* bars show exactly what will change.
4. **Create account**: your name, user name, password, computer name, time zone, language, keyboard, swap.
5. **Review**: tick the confirmation, optionally switch on **Dry run**, and start.
6. Restart. The PC boots the installer **once**. A text screen shows progress (about 5-15 minutes),
   then the PC restarts into a menu with **CutefishOS** and **Windows**.

| | | |
|---|---|---|
| ![Choose image](docs/screenshots/1-image.png) | ![Account](docs/screenshots/3-account.png) | ![Review](docs/screenshots/4-review.png) |

## If something goes wrong

* **The install fails**: the screen shows the error and the next restart goes to Windows as before.
  Run `CutefishSetup.exe` again: it finds the partitions it made and offers **Re-run installer**.
  The full log is `cutefish-setup\install.log` on the hidden `CFSETUP` partition.
* **The install screen stays black for more than 2-3 minutes**: press `Ctrl+Alt+F2`, log in as `cutefish` /
  `live`, and run `sudo bash /run/live/medium/cutefish-setup/install.sh`.
* **The PC goes straight to Windows after the install**: Windows updates sometimes reset the boot order.
  Choose **CutefishOS** in your PC's boot menu (often F12, F11 or Esc at power-on), or move it to the top
  of the boot order in the firmware settings.

When reporting a problem, please attach `install.log` (with any personal details removed).

## What it changes on your PC

| Where | Change |
|---|---|
| The partition you chose | deleted (*Erase*) or made smaller (*Shrink*) |
| New partition `CutefishOS` | the installed system |
| New partition `CFSETUP` (~2 GB, no drive letter) | the installer. You can delete it after a successful install |
| Boot menu | a `CutefishOS` entry, with a menu to choose CutefishOS or Windows. Windows' own boot files are not modified |
| BitLocker (if on for Windows) | paused for 3 restarts so the boot change does not ask for the recovery key |

Your password is stored on the `CFSETUP` partition only until the installer has used it, then it is deleted.

## Removing CutefishOS

1. Boot Windows. In **Disk Management**, delete the `CutefishOS` and `CFSETUP` partitions, then extend or
   create a partition in the freed space.
2. In an administrator terminal, remove the CutefishOS boot loader and boot entry:
   ```bat
   mountvol S: /s
   rmdir /s /q S:\EFI\debian
   mountvol S: /d
   bcdedit /enum firmware
   bcdedit /delete {id-of-the-CutefishOS-entry}
   ```

## Building from source

Run `build.cmd` on Windows. It uses the C# compiler built into Windows and produces `CutefishSetup.exe`.

## License

[MIT](LICENSE), provided **as is, without warranty of any kind**.
