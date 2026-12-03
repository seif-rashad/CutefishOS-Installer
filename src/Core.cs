// CutefishOS Setup - installer logic (no UI). C# 5 so the compiler that ships with Windows can build it.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

[assembly: AssemblyTitle("CutefishOS Setup")]
[assembly: AssemblyProduct("CutefishOS Setup")]
[assembly: AssemblyVersion("1.0.5.0")]
[assembly: AssemblyFileVersion("1.0.5.0")]

namespace CutefishSetup
{
    static class Shell
    {
        public static string PS(string script)
        {
            string full =
                "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';" +
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8;\ntry{\n" + script +
                "\n}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}";
            string args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
                          Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
            string output;
            int code = Exe("powershell.exe", args, out output);
            if (code != 0) throw new Exception(output.Trim().Length > 0 ? output.Trim() : "PowerShell failed (" + code + ")");
            return output;
        }

        public static Process Start(string file, string args)
        {
            var psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            return Process.Start(psi);
        }

        public static int Exe(string file, string args, out string output)
        {
            using (var p = Start(file, args))
            {
                var err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                output = o + err.Result;
                return p.ExitCode;
            }
        }

        public static string Q(string s) { return "'" + s.Replace("'", "''") + "'"; }

        public static string B64(string s) { return Convert.ToBase64String(new UTF8Encoding(false).GetBytes(s)); }

        public static void WriteLf(string path, string text)
        {
            File.WriteAllText(path, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
        }

        public static string Resource(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null) throw new Exception("embedded file missing: " + name);
                using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
            }
        }

        [DllImport("kernel32.dll")]
        static extern bool GetFirmwareType(out int type);

        public static bool IsUefi()
        {
            int t;
            try { return GetFirmwareType(out t) && t == 2; } catch { return false; }
        }

        public static string SecureBoot()
        {
            try
            {
                object v = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled", null);
                if (v != null) return Convert.ToInt32(v) == 1 ? "On" : "Off";
            }
            catch { }
            return "Unknown";
        }

        public static string Gb(long bytes) { return (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB"; }
    }

    public class PartInfo
    {
        public int Disk, Number;
        public string Letter = "", GptType = "", Guid = "", Style = "", Bus = "", DiskName = "", FS = "", Label = "";
        public long Size, Offset, Free = -1, VolSize = -1;
        public bool IsBoot, IsSystem;

        public long Used { get { return VolSize > 0 && Free >= 0 ? VolSize - Free : -1; } }
        public string PartUuid { get { return Guid.Trim('{', '}').ToLowerInvariant(); } }
        public string Name { get { return Letter.Length > 0 ? Letter + ":" : "Partition " + Number; } }

        // Properties for the UI cards (WPF binds to properties, not fields).
        public string CardTitle { get { return Name + (Label.Length > 0 ? "  " + Label : ""); } }
        public string CardDetail
        {
            get
            {
                string used = Used >= 0 ? " · " + Shell.Gb(Used) + " used" : "";
                return Shell.Gb(Size) + " " + FS + used;
            }
        }
        public string CardDisk { get { return "Disk " + Disk + " · " + DiskName; } }
        public double UsedFraction { get { return VolSize > 0 && Used >= 0 ? Math.Max(0.02, (double)Used / VolSize) : 0; } }

        public override string ToString() { return CardTitle + "  " + CardDetail + "  (" + CardDisk + ")"; }

        public const string BasicData = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}";
        public const string EspType = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}";
        public const string MsrType = "{e3c9e316-0b5c-4db8-817d-f92df00215ae}";
        public const string RecoveryType = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}";

        public static string SystemLetter { get { return (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").Substring(0, 1).ToUpperInvariant(); } }

        public bool Eligible
        {
            get
            {
                return Style == "GPT" && GptType == BasicData && !IsBoot && !IsSystem && Letter != SystemLetter &&
                       Label != "CFSETUP" && Label != "CFROOT" && Bus != "USB" && Bus != "File Backed Virtual";
            }
        }

        public static List<PartInfo> Query()
        {
            const string script = @"
foreach ($p in Get-Partition) {
  $d = Get-Disk -Number $p.DiskNumber
  $v = $null; try { $v = $p | Get-Volume -ErrorAction Stop } catch {}
  $l = ''; if ([string]$p.DriveLetter -match '^[A-Za-z]$') { $l = [string]$p.DriveLetter }
  $f = @($p.DiskNumber, $p.PartitionNumber, $l, $p.Size, $p.Offset, $p.GptType, $p.Guid, $p.IsBoot, $p.IsSystem,
         $d.PartitionStyle, $d.BusType, $d.FriendlyName,
         $(if ($v) { $v.FileSystem } else { '' }), $(if ($v) { $v.FileSystemLabel } else { '' }),
         $(if ($v) { $v.SizeRemaining } else { -1 }), $(if ($v) { $v.Size } else { -1 }))
  ($f | ForEach-Object { ([string]$_) -replace '[|\r\n]', ' ' }) -join '|'
}";
            var list = new List<PartInfo>();
            foreach (string raw in Shell.PS(script).Split('\n'))
            {
                string[] f = raw.TrimEnd('\r').Split('|');
                if (f.Length < 16) continue;
                var p = new PartInfo();
                p.Disk = int.Parse(f[0]); p.Number = int.Parse(f[1]); p.Letter = f[2].ToUpperInvariant();
                p.Size = long.Parse(f[3]); p.Offset = long.Parse(f[4]);
                p.GptType = (f[5] ?? "").ToLowerInvariant(); p.Guid = f[6];
                p.IsBoot = f[7] == "True"; p.IsSystem = f[8] == "True";
                p.Style = f[9]; p.Bus = f[10]; p.DiskName = f[11]; p.FS = f[12]; p.Label = f[13];
                long.TryParse(f[14], out p.Free); long.TryParse(f[15], out p.VolSize);
                list.Add(p);
            }
            return list;
        }

        public static long ShrinkMin(PartInfo p)
        {
            return long.Parse(Shell.PS("(Get-PartitionSupportedSize -DiskNumber " + p.Disk + " -PartitionNumber " + p.Number + ").SizeMin").Trim());
        }
    }

    class IsoInfo
    {
        public string Description;
        public long Bytes;
    }

    class Options
    {
        public string Iso, User, FullName, Password, Host, TimeZone, Locale, Keymap;
        public PartInfo Target;
        public bool Shrink, DryRun, Rerun;
        public long LinuxBytes;
        public int SwapMb;
    }

    class Installer
    {
        public const long MB = 1048576L, GB = 1073741824L;
        public const long MinRoot = 12 * GB;
        public const string SetupLabel = "CFSETUP", RootLabel = "CFROOT", BootLabel = "CutefishOS Setup";

        readonly Action<string> log;
        readonly Action<double, string> stage;

        public Installer(Action<string> log, Action<double, string> stage)
        {
            this.log = log;
            this.stage = stage ?? delegate { };
        }

        static readonly string[] Reserved = {
            "root","daemon","bin","sys","sync","games","man","lp","mail","news","uucp","proxy","www-data","backup",
            "list","irc","nobody","messagebus","polkitd","sddm","lightdm","avahi","colord","pulse","rtkit","saned",
            "cutefish","admin","sudo","users","systemd-network","systemd-timesync","_apt","tss","geoclue" };

        public static string ValidateAccount(Options o)
        {
            if (!Regex.IsMatch(o.User ?? "", "^[a-z_][a-z0-9_-]{0,31}$"))
                return "User name: lower-case letters, digits, '-' or '_', starting with a letter.";
            if (Reserved.Contains(o.User) || o.User.StartsWith("systemd-"))
                return "The user name '" + o.User + "' is reserved by the system. Pick another one.";
            if (string.IsNullOrEmpty(o.Password)) return "Choose a password.";
            if (o.Password.IndexOfAny(new[] { '\r', '\n' }) >= 0) return "The password cannot contain line breaks.";
            if (!Regex.IsMatch(o.Host ?? "", "^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$"))
                return "Computer name: lower-case letters, digits and '-' only.";
            if (!Regex.IsMatch(o.TimeZone ?? "", "^[A-Za-z0-9_+/-]+$")) return "The time zone looks wrong (example: Africa/Cairo).";
            if (!Regex.IsMatch(o.Keymap ?? "", "^[a-z,]+$")) return "The keyboard layout looks wrong (example: us or us,ara).";
            if (!Regex.IsMatch(o.Locale ?? "", "^[A-Za-z_@.0-9-]+$")) return "The language looks wrong (example: en_US.UTF-8).";
            if ((o.FullName ?? "").IndexOfAny(new[] { ':', ',', '=', '\n', '\r' }) >= 0) return "The full name cannot contain : , or =";
            return null;
        }

        void Log(string s) { log(s); }

        // Mounts the ISO, checks it is a Debian live image, reads its description, unmounts.
        public static IsoInfo ProbeIso(string iso)
        {
            string drive = Shell.PS("$i = Mount-DiskImage -ImagePath " + Shell.Q(iso) + " -PassThru; ($i | Get-Volume).DriveLetter").Trim() + ":\\";
            try
            {
                CheckIsoLayout(drive);
                var info = new IsoInfo();
                info.Description = File.ReadAllText(Path.Combine(drive, @".disk\info")).Trim();
                info.Bytes = Directory.GetFiles(drive, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                return info;
            }
            finally
            {
                try { Shell.PS("Dismount-DiskImage -ImagePath " + Shell.Q(iso) + " | Out-Null"); } catch { }
            }
        }

        static void CheckIsoLayout(string drive)
        {
            if (drive.Length != 3) throw new Exception("Windows could not open this ISO.");
            foreach (string f in new[] { @"live\filesystem.squashfs", @"live\vmlinuz", @"live\initrd.img", @"EFI\boot\bootx64.efi", @".disk\info" })
                if (!File.Exists(Path.Combine(drive, f)))
                    throw new Exception("This is not a Debian live image this tool understands (missing " + f + ").");
            if (new FileInfo(Path.Combine(drive, @"live\filesystem.squashfs")).Length >= 4 * GB - 1)
                throw new Exception("filesystem.squashfs is bigger than 4 GB and cannot be stored on FAT32.");
        }

        public static long SetupSizeFor(long isoBytes) { return Math.Max(1 * GB, (isoBytes + 400 * MB + MB - 1) / MB * MB); }

        public void Run(Options o)
        {
            stage(0.02, "Checking this PC");
            Log("Checking the computer...");
            if (!Shell.IsUefi()) throw new Exception("This PC starts Windows in legacy BIOS mode. CutefishOS Setup only supports UEFI.");
            List<PartInfo> parts = PartInfo.Query();
            PartInfo esp = parts.FirstOrDefault(p => p.GptType == PartInfo.EspType && p.IsSystem)
                        ?? parts.FirstOrDefault(p => p.GptType == PartInfo.EspType);
            if (esp == null) throw new Exception("No EFI system partition found.");
            Log("  UEFI: yes.  EFI system partition: disk " + esp.Disk + " partition " + esp.Number);

            if (o.Rerun) { Rerun(o, parts, esp); return; }

            string isoDrive = null;
            try
            {
                stage(0.06, "Opening the ISO");
                Log("Opening the ISO...");
                isoDrive = Shell.PS("$i = Mount-DiskImage -ImagePath " + Shell.Q(o.Iso) + " -PassThru; ($i | Get-Volume).DriveLetter").Trim() + ":\\";
                CheckIsoLayout(isoDrive);
                long isoBytes = Directory.GetFiles(isoDrive, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                Log("  " + File.ReadAllText(Path.Combine(isoDrive, @".disk\info")).Trim());
                long setupSize = SetupSizeFor(isoBytes);

                // Re-read the target so we never act on stale data.
                PartInfo t = parts.FirstOrDefault(p => p.Disk == o.Target.Disk && p.Number == o.Target.Number);
                if (t == null || t.Offset != o.Target.Offset || t.Size != o.Target.Size || t.Guid != o.Target.Guid)
                    throw new Exception("The selected partition changed since it was listed. Go back and pick it again.");
                if (!t.Eligible)
                    throw new Exception("Refusing to touch this partition (Windows, system or non-GPT).");
                string isoLetter = Path.GetPathRoot(Path.GetFullPath(o.Iso)).Substring(0, 1).ToUpperInvariant();
                if (!o.Shrink && t.Letter.Length > 0 && isoLetter == t.Letter)
                    throw new Exception("The ISO is stored on the partition that would be erased. Move it to another drive first.");

                long rootOffset, rootSize, setupOffset, newSize = 0;
                if (!o.Shrink)
                {
                    rootOffset = t.Offset;
                    rootSize = (t.Size - setupSize) / MB * MB;
                    setupOffset = rootOffset + rootSize;
                    setupSize = t.Size - rootSize;
                }
                else
                {
                    long linux = o.LinuxBytes / MB * MB;
                    newSize = (t.Size - linux) / MB * MB;
                    long min = PartInfo.ShrinkMin(t);
                    if (newSize < min + GB)
                        throw new Exception("Windows can only shrink " + t.Name + " down to " + Shell.Gb(min) + ". Choose a smaller size for CutefishOS.");
                    rootOffset = t.Offset + newSize;
                    rootSize = linux - setupSize;
                    setupOffset = rootOffset + rootSize;
                    setupSize = t.Offset + t.Size - setupOffset;
                }
                if (rootSize < MinRoot) throw new Exception("Not enough space: CutefishOS needs at least " + Shell.Gb(MinRoot + setupSize) + ".");

                Log("");
                Log("Plan:");
                if (o.Shrink) Log("  - shrink " + t + " to " + Shell.Gb(newSize));
                else Log("  - ERASE " + t);
                Log("  - new CutefishOS partition: " + Shell.Gb(rootSize) + " (ext4, formatted later by the installer)");
                Log("  - new setup partition \"" + SetupLabel + "\": " + Shell.Gb(setupSize) + " (FAT32, holds the live system)");
                Log("  - one-time UEFI boot entry \"" + BootLabel + "\", boot loader written to the EFI partition after install");
                Log("  - user '" + o.User + "', computer '" + o.Host + "', " + o.TimeZone + ", " + o.Locale + ", keyboard " + o.Keymap + ", swap " + o.SwapMb + " MB");
                if (o.DryRun) { Log(""); Log("Dry run: nothing was changed."); stage(1, "Dry run finished"); return; }

                SuspendBitLocker();

                stage(0.12, o.Shrink ? "Shrinking " + t.Name : "Erasing " + t.Name + " and creating partitions");
                Log("");
                Log("Partitioning...");
                string partScript;
                if (!o.Shrink)
                    partScript = "Remove-Partition -DiskNumber " + t.Disk + " -PartitionNumber " + t.Number + " -Confirm:$false\n";
                else
                    partScript = "Resize-Partition -DiskNumber " + t.Disk + " -PartitionNumber " + t.Number + " -Size " + newSize + "\n";
                partScript +=
                    "Start-Sleep -Seconds 2\n" +
                    "$r = New-Partition -DiskNumber " + t.Disk + " -Offset " + rootOffset + " -Size " + rootSize + "\n" +
                    "$r | Set-Partition -NoDefaultDriveLetter $true\n" +
                    "$r | Format-Volume -FileSystem exFAT -NewFileSystemLabel " + RootLabel + " -Force -Confirm:$false | Out-Null\n" +
                    "Start-Sleep -Seconds 1\n" +
                    "$r = Get-Partition -DiskNumber " + t.Disk + " -PartitionNumber $r.PartitionNumber\n" +
                    "foreach ($a in @($r.AccessPaths)) { if ($a -match '^[A-Z]:\\\\$') { $r | Remove-PartitionAccessPath -AccessPath $a } }\n" +
                    "$s = New-Partition -DiskNumber " + t.Disk + " -Offset " + setupOffset + " -Size " + setupSize + " -AssignDriveLetter\n" +
                    "$s | Format-Volume -FileSystem FAT32 -NewFileSystemLabel " + SetupLabel + " -Force -Confirm:$false | Out-Null\n" +
                    "$r = Get-Partition -DiskNumber " + t.Disk + " -PartitionNumber $r.PartitionNumber\n" +
                    "$s = Get-Partition -DiskNumber " + t.Disk + " -PartitionNumber $s.PartitionNumber\n" +
                    "'ROOT|' + $r.Guid + '|' + $r.Size\n" +
                    "'SETUP|' + $s.DriveLetter + '|' + $s.PartitionNumber";
                string outp = Shell.PS(partScript);
                string rootGuid = null, setupLetter = null, setupNumber = null; long rootActual = 0;
                foreach (string line in outp.Split('\n'))
                {
                    string[] f = line.Trim().Split('|');
                    if (f[0] == "ROOT" && f.Length == 3) { rootGuid = f[1]; rootActual = long.Parse(f[2]); }
                    if (f[0] == "SETUP" && f.Length == 3) { setupLetter = f[1].Trim(); setupNumber = f[2]; }
                }
                if (rootGuid == null || string.IsNullOrEmpty(setupLetter)) throw new Exception("Partitioning did not report the new partitions:\n" + outp);
                Log("  done.");

                string dest = setupLetter + ":\\";
                stage(0.25, "Copying the live system");
                Log("Copying the live system to the setup partition...");
                CopyWithProgress(isoDrive, dest, isoBytes, 0.25, 0.9);
                Log("  done.");

                stage(0.92, "Writing the installer settings");
                string grubCfg = Path.Combine(dest, @"boot\grub\grub.cfg");
                string orig = Path.Combine(dest, @"boot\grub\grub-live-original.cfg");
                if (File.Exists(grubCfg)) { if (File.Exists(orig)) File.Delete(orig); File.Move(grubCfg, orig); }
                Shell.WriteLf(grubCfg, GrubCfg());
                WriteSetupFiles(dest, o, PartUuid(rootGuid), rootActual, esp.PartUuid);

                stage(0.96, "Adding the boot entry");
                AddBootEntry(dest);

                Shell.PS("$p = Get-Partition -DiskNumber " + t.Disk + " -PartitionNumber " + setupNumber + "\n" +
                         "$p | Set-Partition -NoDefaultDriveLetter $true\n" +
                         "$p | Remove-PartitionAccessPath -AccessPath " + Shell.Q(dest));
                Log("");
                Log("All set. Restart the PC: it boots the installer once, installs CutefishOS by itself");
                Log("(5-15 min) and restarts into a menu with CutefishOS and Windows.");
                stage(1, "Ready");
            }
            finally
            {
                if (isoDrive != null)
                    try { Shell.PS("Dismount-DiskImage -ImagePath " + Shell.Q(o.Iso) + " | Out-Null"); } catch { }
            }
        }

        void CopyWithProgress(string src, string dest, long total, double from, double to)
        {
            var drive = new DriveInfo(dest.Substring(0, 1));
            long baseUsed = drive.TotalSize - drive.AvailableFreeSpace;
            using (var p = Shell.Start("robocopy.exe", src + " " + dest + " /E /R:1 /W:1 /NP /NFL /NDL /NJH /NJS /XJ"))
            {
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                while (!p.WaitForExit(400))
                {
                    try
                    {
                        drive = new DriveInfo(dest.Substring(0, 1));
                        long done = drive.TotalSize - drive.AvailableFreeSpace - baseUsed;
                        double f = Math.Max(0, Math.Min(1, (double)done / Math.Max(1, total)));
                        stage(from + (to - from) * f, "Copying the live system · " + (int)(f * 100) + "%");
                    }
                    catch { }
                }
                if (p.ExitCode >= 8) throw new Exception("Copying files failed (robocopy " + p.ExitCode + "):\n" + outTask.Result + errTask.Result);
            }
            string ignored;
            Shell.Exe("attrib.exe", "-R \"" + dest + "*\" /S /D", out ignored);
        }

        // Existing setup partition: write fresh settings and boot the installer again.
        void Rerun(Options o, List<PartInfo> parts, PartInfo esp)
        {
            stage(0.2, "Finding the earlier setup partitions");
            string found = Shell.PS(
                "$v = Get-Volume | Where-Object FileSystemLabel -eq " + Shell.Q(SetupLabel) + " | Select-Object -First 1\n" +
                "if (-not $v) { throw 'No CFSETUP partition found.' }\n" +
                "$p = $v | Get-Partition\n" +
                "$had = [string]$p.DriveLetter -match '^[A-Za-z]$'\n" +
                "if (-not $had) { $p | Add-PartitionAccessPath -AssignDriveLetter; Start-Sleep 1; $p = Get-Partition -DiskNumber $p.DiskNumber -PartitionNumber $p.PartitionNumber }\n" +
                "'' + $p.DiskNumber + '|' + $p.PartitionNumber + '|' + $p.DriveLetter + '|' + $had").Trim();
            string[] f = found.Split('|');
            string dest = f[2] + ":\\";
            try
            {
                string conf = Path.Combine(dest, @"cutefish-setup\setup.conf");
                if (!File.Exists(conf)) throw new Exception("The CFSETUP partition has no cutefish-setup\\setup.conf.");
                var kv = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(conf))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) kv[line.Substring(0, i)] = line.Substring(i + 1);
                }
                string rootUuid = kv.ContainsKey("ROOT_PARTUUID") ? kv["ROOT_PARTUUID"] : "";
                PartInfo root = parts.FirstOrDefault(p => p.PartUuid == rootUuid);
                if (root == null) throw new Exception("The CutefishOS partition recorded in setup.conf no longer exists.");
                Log("  setup partition " + dest + ", CutefishOS partition: disk " + root.Disk + " partition " + root.Number + " (" + Shell.Gb(root.Size) + ")");
                if (o.DryRun) { Log("Dry run: nothing was changed."); stage(1, "Dry run finished"); return; }
                SuspendBitLocker();
                stage(0.6, "Writing the installer settings");
                WriteSetupFiles(dest, o, rootUuid, root.Size, esp.PartUuid);
                Shell.WriteLf(Path.Combine(dest, @"boot\grub\grub.cfg"), GrubCfg());
                stage(0.85, "Adding the boot entry");
                AddBootEntry(dest);
                Log("");
                Log("All set. Restart the PC to run the installer again.");
                stage(1, "Ready");
            }
            finally
            {
                if (f.Length > 3 && f[3] != "True")
                    try { Shell.PS("Get-Partition -DiskNumber " + f[0] + " -PartitionNumber " + f[1] + " | Remove-PartitionAccessPath -AccessPath " + Shell.Q(dest)); } catch { }
            }
        }

        static string PartUuid(string guid) { return guid.Trim().Trim('{', '}').ToLowerInvariant(); }

        void SuspendBitLocker()
        {
            try
            {
                string r = Shell.PS(
                    "$b = Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction Stop\n" +
                    "if ($b.ProtectionStatus -eq 'On') { Suspend-BitLocker -MountPoint $env:SystemDrive -RebootCount 3 | Out-Null; 'suspended' } else { 'off' }").Trim();
                if (r == "suspended") Log("BitLocker is on for Windows: suspended for 3 restarts so the boot change does not ask for the recovery key.");
            }
            catch { /* BitLocker not available on this edition */ }
        }

        void WriteSetupFiles(string dest, Options o, string rootUuid, long rootSize, string espUuid)
        {
            string dir = Path.Combine(dest, "cutefish-setup");
            Directory.CreateDirectory(dir);
            Shell.WriteLf(Path.Combine(dir, "install.sh"), Shell.Resource("install.sh"));
            Shell.WriteLf(Path.Combine(dir, "hook.sh"), Shell.Resource("hook.sh"));
            // Boot menu theme: embedded as "grub-theme.<file>", installed by install.sh.
            string themeDir = Path.Combine(dir, "grub-theme");
            if (Directory.Exists(themeDir)) Directory.Delete(themeDir, true);
            Directory.CreateDirectory(themeDir);
            var asm = Assembly.GetExecutingAssembly();
            foreach (string res in asm.GetManifestResourceNames())
            {
                if (!res.StartsWith("grub-theme.")) continue;
                string file = Path.Combine(themeDir, res.Substring("grub-theme.".Length));
                using (var s = asm.GetManifestResourceStream(res))
                using (var f = File.Create(file))
                    s.CopyTo(f);
            }
            var sb = new StringBuilder();
            sb.Append("CF_VERSION=1\n");
            sb.Append("ROOT_PARTUUID=" + rootUuid + "\n");
            sb.Append("ROOT_SIZE=" + rootSize + "\n");
            sb.Append("ESP_PARTUUID=" + espUuid + "\n");
            sb.Append("USER_B64=" + Shell.B64(o.User) + "\n");
            sb.Append("NAME_B64=" + Shell.B64(o.FullName ?? "") + "\n");
            sb.Append("PASS_B64=" + Shell.B64(o.Password) + "\n");
            sb.Append("HOST=" + o.Host + "\n");
            sb.Append("TZ=" + o.TimeZone + "\n");
            sb.Append("LOCALE=" + o.Locale + "\n");
            sb.Append("KEYMAP=" + o.Keymap + "\n");
            sb.Append("SWAP_MB=" + o.SwapMb + "\n");
            Shell.WriteLf(Path.Combine(dir, "setup.conf"), sb.ToString());
            foreach (string stale in new[] { "STATUS", "install.log" })
                if (File.Exists(Path.Combine(dir, stale))) File.Delete(Path.Combine(dir, stale));
            Shell.WriteLf(Path.Combine(dir, "README.txt"),
                "This partition was made by CutefishOS Setup. It holds the CutefishOS live system and the\n" +
                "automatic installer. After a successful install you may delete it in Disk Management.\n" +
                "install.log / STATUS show the result of the last install. Your password is erased from\n" +
                "setup.conf as soon as the installer has used it.\n");
        }

        public static string GrubCfg()
        {
            const string common = "boot=live components username=cutefish hostname=cutefish nouveau.atomic=1 noeject noprompt";
            return
                "# Written by CutefishOS Setup. The ISO's own menu is in grub-live-original.cfg\n" +
                "insmod part_gpt\ninsmod fat\ninsmod all_video\ninsmod gfxterm\n" +
                "search --no-floppy --set=root --file /cutefish-setup/hook.sh\n" +
                "if loadfont /boot/grub/unicode.pf2 ; then set gfxmode=auto ; terminal_output gfxterm ; fi\n" +
                "set gfxpayload=keep\nset default=0\nset timeout=8\nset timeout_style=menu\n\n" +
                "menuentry \"Install CutefishOS now (automatic)\" {\n" +
                "\tlinux /live/vmlinuz " + common + " quiet loglevel=3 plymouth.enable=0 systemd.unit=multi-user.target " +
                "systemd.mask=getty@tty1.service hooks=file:///run/live/medium/cutefish-setup/hook.sh\n" +
                "\tinitrd /live/initrd.img\n}\n" +
                "menuentry \"Try CutefishOS live (no install)\" {\n" +
                "\tlinux /live/vmlinuz " + common + " quiet splash loglevel=3 plymouth.force-scale=1\n" +
                "\tinitrd /live/initrd.img\n}\n" +
                "menuentry \"Start Windows\" {\n\tinsmod chain\n" +
                "\tsearch --no-floppy --set=root --file /EFI/Microsoft/Boot/bootmgfw.efi\n" +
                "\tchainloader /EFI/Microsoft/Boot/bootmgfw.efi\n}\n" +
                "menuentry \"UEFI firmware settings\" {\n\tfwsetup\n}\n";
        }

        void AddBootEntry(string dest)
        {
            Log("Adding a one-time UEFI boot entry...");
            string o;
            Shell.Exe("bcdedit.exe", "/enum firmware", out o);
            foreach (string block in Regex.Split(o.Replace("\r", ""), @"\n\s*\n"))
            {
                Match id0 = Regex.Match(block, @"^identifier\s+(\{[0-9a-fA-F-]{36}\})\s*$", RegexOptions.Multiline);
                Match ds0 = Regex.Match(block, @"^description\s+(.+?)\s*$", RegexOptions.Multiline);
                if (id0.Success && ds0.Success && ds0.Groups[1].Value == BootLabel)
                {
                    string ignored;
                    Shell.Exe("bcdedit.exe", "/delete " + id0.Groups[1].Value, out ignored);
                }
            }

            if (Shell.Exe("bcdedit.exe", "/copy {bootmgr} /d \"" + BootLabel + "\"", out o) != 0)
                throw new Exception("bcdedit /copy failed:\n" + o);
            Match g = Regex.Match(o, @"\{[0-9a-fA-F-]{36}\}");
            if (!g.Success) throw new Exception("bcdedit did not return an id:\n" + o);
            string id = g.Value;
            Check("bcdedit.exe", "/set " + id + " device partition=" + dest.TrimEnd('\\'));
            Check("bcdedit.exe", "/set " + id + " path \\EFI\\boot\\bootx64.efi");
            Check("bcdedit.exe", "/set {fwbootmgr} bootsequence " + id);
            Log("  next restart boots \"" + BootLabel + "\" once; later restarts go back to normal.");
        }

        static void Check(string exe, string args)
        {
            string o;
            if (Shell.Exe(exe, args, out o) != 0) throw new Exception(exe + " " + args + " failed:\n" + o);
        }
    }

    // A dropdown option: what the installer receives (Code), what people read (Name), and a grey hint.
    public class Choice
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public string Hint { get; set; }
        public override string ToString() { return Name; }
    }

    static class Regional
    {
        static readonly string[] LocaleCodes = {
            "en_US", "en_GB", "ar_EG", "ar_SA", "ar_AE", "de_DE", "fr_FR", "es_ES", "es_MX", "it_IT", "pt_BR", "pt_PT",
            "nl_NL", "pl_PL", "ru_RU", "uk_UA", "tr_TR", "el_GR", "cs_CZ", "hu_HU", "ro_RO", "sv_SE", "fa_IR", "he_IL",
            "hi_IN", "id_ID", "vi_VN", "th_TH", "zh_CN", "zh_TW", "ja_JP", "ko_KR" };

        public static List<Choice> Languages()
        {
            var list = new List<Choice>();
            foreach (string c in LocaleCodes)
            {
                string name = c, native = "";
                try
                {
                    var ci = new CultureInfo(c.Replace('_', '-'));
                    name = ci.EnglishName.Replace(", International Sort", "");
                    // Hint: the language's own name (no region, which would mix text directions for Arabic etc.)
                    var lang = ci.IsNeutralCulture ? ci : ci.Parent;
                    native = lang.NativeName != lang.EnglishName ? lang.NativeName : "";
                }
                catch { }
                list.Add(new Choice { Code = c + ".UTF-8", Name = name, Hint = native });
            }
            return list;
        }

        // XKB layouts. Scripts that cannot type Latin letters are paired with US English (switch with Alt+Shift).
        public static readonly Choice[] Keyboards = {
            K("us", "English (US)"), K("gb", "English (UK)"),
            K("us,ara", "English (US) + Arabic"), K("de", "German"), K("fr", "French"), K("es", "Spanish"),
            K("latam", "Spanish (Latin America)"), K("it", "Italian"), K("pt", "Portuguese"), K("br", "Portuguese (Brazil)"),
            K("nl", "Dutch"), K("pl", "Polish"), K("us,ru", "English (US) + Russian"), K("us,ua", "English (US) + Ukrainian"),
            K("tr", "Turkish"), K("us,gr", "English (US) + Greek"), K("cz", "Czech"), K("hu", "Hungarian"), K("ro", "Romanian"),
            K("se", "Swedish"), K("no", "Norwegian"), K("dk", "Danish"), K("fi", "Finnish"), K("ch", "Swiss German"),
            K("be", "Belgian"), K("ca", "Canadian French"), K("us,ir", "English (US) + Persian"), K("us,il", "English (US) + Hebrew"),
            K("in", "Indian"), K("jp", "Japanese"), K("kr", "Korean"), K("cn", "Chinese") };

        static Choice K(string code, string name) { return new Choice { Code = code, Name = name, Hint = code }; }

        // Best match for a Windows culture such as "en-US" or "ar-EG".
        public static string KeyboardFor(CultureInfo ci)
        {
            var map = new Dictionary<string, string> {
                {"en-GB","gb"}, {"es-MX","latam"}, {"pt-BR","br"}, {"fr-CA","ca"}, {"de-CH","ch"}, {"nl-BE","be"}, {"fr-BE","be"},
                {"en","us"}, {"ar","us,ara"}, {"de","de"}, {"fr","fr"}, {"es","es"}, {"it","it"}, {"pt","pt"}, {"nl","nl"}, {"pl","pl"},
                {"ru","us,ru"}, {"uk","us,ua"}, {"tr","tr"}, {"el","us,gr"}, {"cs","cz"}, {"hu","hu"}, {"ro","ro"}, {"sv","se"},
                {"nb","no"}, {"da","dk"}, {"fi","fi"}, {"fa","us,ir"}, {"he","us,il"}, {"hi","in"}, {"ja","jp"}, {"ko","kr"}, {"zh","cn"} };
            string v;
            if (ci == null) return "us";
            if (map.TryGetValue(ci.Name, out v)) return v;
            if (map.TryGetValue(ci.TwoLetterISOLanguageName, out v)) return v;
            return "us";
        }
    }

    static class TimeZones
    {
        public static readonly string[] Common = {
            "UTC", "Africa/Cairo", "Africa/Johannesburg", "Africa/Lagos", "Africa/Nairobi", "Africa/Casablanca", "Africa/Tripoli", "Africa/Khartoum",
            "America/New_York", "America/Chicago", "America/Denver", "America/Los_Angeles", "America/Sao_Paulo", "America/Mexico_City", "America/Toronto",
            "Asia/Dubai", "Asia/Riyadh", "Asia/Kuwait", "Asia/Baghdad", "Asia/Amman", "Asia/Beirut", "Asia/Damascus", "Asia/Jerusalem", "Asia/Tehran", "Asia/Karachi",
            "Asia/Kolkata", "Asia/Dhaka", "Asia/Bangkok", "Asia/Shanghai", "Asia/Singapore", "Asia/Tokyo", "Asia/Seoul",
            "Australia/Sydney", "Europe/London", "Europe/Paris", "Europe/Berlin", "Europe/Madrid", "Europe/Rome",
            "Europe/Istanbul", "Europe/Moscow", "Europe/Kyiv", "Pacific/Auckland" };

        static readonly Dictionary<string, string> Map = new Dictionary<string, string> {
            {"Egypt Standard Time","Africa/Cairo"}, {"South Africa Standard Time","Africa/Johannesburg"},
            {"W. Central Africa Standard Time","Africa/Lagos"}, {"E. Africa Standard Time","Africa/Nairobi"},
            {"Morocco Standard Time","Africa/Casablanca"}, {"Eastern Standard Time","America/New_York"},
            {"Central Standard Time","America/Chicago"}, {"Mountain Standard Time","America/Denver"},
            {"Pacific Standard Time","America/Los_Angeles"}, {"E. South America Standard Time","America/Sao_Paulo"},
            {"Central Standard Time (Mexico)","America/Mexico_City"}, {"Arabian Standard Time","Asia/Dubai"},
            {"Arab Standard Time","Asia/Riyadh"}, {"Arabic Standard Time","Asia/Baghdad"}, {"Jordan Standard Time","Asia/Amman"},
            {"Middle East Standard Time","Asia/Beirut"}, {"Israel Standard Time","Asia/Jerusalem"}, {"Iran Standard Time","Asia/Tehran"},
            {"Pakistan Standard Time","Asia/Karachi"}, {"India Standard Time","Asia/Kolkata"}, {"Bangladesh Standard Time","Asia/Dhaka"},
            {"SE Asia Standard Time","Asia/Bangkok"}, {"China Standard Time","Asia/Shanghai"}, {"Singapore Standard Time","Asia/Singapore"},
            {"Tokyo Standard Time","Asia/Tokyo"}, {"Korea Standard Time","Asia/Seoul"}, {"AUS Eastern Standard Time","Australia/Sydney"},
            {"GMT Standard Time","Europe/London"}, {"Romance Standard Time","Europe/Paris"}, {"W. Europe Standard Time","Europe/Berlin"},
            {"Turkey Standard Time","Europe/Istanbul"}, {"Russian Standard Time","Europe/Moscow"}, {"FLE Standard Time","Europe/Kyiv"},
            {"New Zealand Standard Time","Pacific/Auckland"}, {"UTC","UTC"}, {"Libya Standard Time","Africa/Tripoli"},
            {"Sudan Standard Time","Africa/Khartoum"}, {"Syria Standard Time","Asia/Damascus"} };

        public static string FromWindows(string id)
        {
            string tz;
            return id != null && Map.TryGetValue(id, out tz) ? tz : "UTC";
        }
    }
}
