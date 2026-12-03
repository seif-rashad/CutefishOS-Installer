#!/bin/bash
# CutefishOS Setup - unattended installer.
# Runs inside the CutefishOS live system, started by hook.sh (or by hand:
#   sudo bash /run/live/medium/cutefish-setup/install.sh)
# Reads cutefish-setup/setup.conf written by CutefishSetup.exe on Windows.

set -Eeuo pipefail
export LC_ALL=C DEBIAN_FRONTEND=noninteractive
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin

MEDIUM="${1:-}"
if [ -z "$MEDIUM" ]; then
    MEDIUM="$(cd "$(dirname "$(readlink -f "$0")")/.." && pwd)"
fi
SETUP="$MEDIUM/cutefish-setup"
CONF="$SETUP/setup.conf"
STATUS_FILE="$SETUP/STATUS"
LOG="$SETUP/install.log"
TARGET=/target
STEP_NO=0
STEP_TOTAL=8
LINUX_GUID=0FC63DAF-8483-4772-8E79-3D69D8477DE4

if [ "$(id -u)" -ne 0 ]; then
    exec sudo bash "$0" "$MEDIUM"
fi

mount -o remount,rw "$MEDIUM" 2>/dev/null || true
if ! : >"$LOG" 2>/dev/null; then
    LOG=/tmp/cutefish-install.log
    : >"$LOG"
fi
exec 3>>"$LOG"

say()   { printf '%s\n' "$*"; printf '[%(%H:%M:%S)T] %s\n' -1 "$*" >&3; }
step()  { STEP_NO=$((STEP_NO + 1)); say ""; say "[$STEP_NO/$STEP_TOTAL] $*"; }
run()   { printf '+ %s\n' "$*" >&3; "$@" >&3 2>&1; }
in_target() { run chroot "$TARGET" "$@"; }
fail()  { say "ERROR: $*"; return 1; }

wipe_secret() {
    if [ -f "$CONF" ]; then
        sed -i '/^PASS_B64=/d' "$CONF" 2>/dev/null || true
        sync
    fi
}

CLEAN_UNMOUNT=1
cleanup() {
    rm -f "$TARGET/usr/sbin/policy-rc.d" 2>/dev/null || true
    if mountpoint -q "$TARGET" 2>/dev/null; then
        if ! umount -R "$TARGET" 2>/dev/null; then
            CLEAN_UNMOUNT=0
            umount -lR "$TARGET" 2>/dev/null || true
        fi
    fi
    sync
}

# The live system cannot unmount the disk it runs from, so a normal shutdown ends in
# unmount/eject errors. Everything is written and synced by now: restart directly.
restart_now() {
    exec 3>&- 2>/dev/null || true
    sync
    mount -o remount,ro "$MEDIUM" 2>/dev/null || true
    sync
    if [ "$CLEAN_UNMOUNT" = 1 ]; then
        systemctl reboot --force --force 2>/dev/null || reboot -f
    fi
    systemctl reboot
}

on_error() {
    local rc=$? line=${BASH_LINENO[0]:-?}
    trap - ERR
    set +e
    say ""
    say "!!! INSTALLATION FAILED (line $line, exit code $rc)"
    say "---- last log lines ----"
    tail -n 15 "$LOG"
    say "------------------------"
    echo "FAILED" >"$STATUS_FILE" 2>/dev/null
    wipe_secret
    cleanup
    say "Windows has not been touched. The full log is cutefish-setup/install.log"
    say "on the CFSETUP partition. Press Enter to restart (the PC will start Windows)."
    read -r -t 600 _ || true
    restart_now
    exit 1
}
trap on_error ERR

chvt 1 2>/dev/null || true
setterm --blank 0 --powersave off 2>/dev/null || true
clear 2>/dev/null || true
say "============================================================"
say "         CutefishOS Setup - automatic installation"
say "============================================================"
say "Do not turn off the computer. This takes about 5-15 minutes."

# ---------------------------------------------------------------- 1. config
step "Reading settings"
[ -f "$CONF" ] || fail "settings file $CONF not found"
declare -A C=()
while IFS= read -r line || [ -n "$line" ]; do
    line=${line%$'\r'}
    [[ $line =~ ^([A-Z0-9_]+)=(.*)$ ]] || continue
    C[${BASH_REMATCH[1]}]=${BASH_REMATCH[2]}
done <"$CONF"

ROOT_PARTUUID=${C[ROOT_PARTUUID]:-}
ROOT_SIZE=${C[ROOT_SIZE]:-}
ESP_PARTUUID=${C[ESP_PARTUUID]:-}
HOST=${C[HOST]:-cutefish}
TZONE=${C[TZ]:-UTC}
LOCALE=${C[LOCALE]:-en_US.UTF-8}
KEYMAP=${C[KEYMAP]:-us}
SWAP_MB=${C[SWAP_MB]:-0}
USERNAME=$(printf '%s' "${C[USER_B64]:-}" | base64 -d 2>/dev/null || true)
FULLNAME=$(printf '%s' "${C[NAME_B64]:-}" | base64 -d 2>/dev/null || true)
PASSWORD=$(printf '%s' "${C[PASS_B64]:-}" | base64 -d 2>/dev/null || true)

uuid_re='^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
[[ $ROOT_PARTUUID =~ $uuid_re ]] || fail "bad ROOT_PARTUUID"
[[ $ESP_PARTUUID =~ $uuid_re ]]  || fail "bad ESP_PARTUUID"
[[ $ROOT_SIZE =~ ^[0-9]+$ ]]     || fail "bad ROOT_SIZE"
[[ $USERNAME =~ ^[a-z_][a-z0-9_-]{0,31}$ ]] || fail "bad user name"
[ -n "$PASSWORD" ] || fail "no password in settings (it is erased after every run; start CutefishSetup.exe again)"
[[ $HOST =~ ^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$ ]] || HOST=cutefish
[[ $TZONE =~ ^[A-Za-z0-9_+/-]+$ ]] || TZONE=UTC
[[ $LOCALE =~ ^[A-Za-z_@.0-9-]+$ ]] || LOCALE=en_US.UTF-8
[[ $KEYMAP =~ ^[a-z,]+$ ]] || KEYMAP=us
[[ $SWAP_MB =~ ^[0-9]+$ ]] || SWAP_MB=0
FULLNAME=${FULLNAME//[:,=$'\n']/ }
say "User: $USERNAME   Computer name: $HOST   Time zone: $TZONE"

# ---------------------------------------------------------------- 2. checks
step "Checking the disk"
[ -d /sys/firmware/efi ] || fail "the system was not started in UEFI mode"
udevadm settle 2>/dev/null || true
ROOT_DEV=$(readlink -f "/dev/disk/by-partuuid/$ROOT_PARTUUID" 2>/dev/null || true)
ESP_DEV=$(readlink -f "/dev/disk/by-partuuid/$ESP_PARTUUID" 2>/dev/null || true)
[ -b "$ROOT_DEV" ] || fail "target partition $ROOT_PARTUUID not found"
[ -b "$ESP_DEV" ]  || fail "EFI system partition $ESP_PARTUUID not found"

disk_of() { echo "/dev/$(lsblk -ndo PKNAME "$1")"; }
partn_of() { cat "/sys/class/block/$(basename "$1")/partition"; }
ROOT_DISK=$(disk_of "$ROOT_DEV"); ROOT_PARTN=$(partn_of "$ROOT_DEV")
ESP_DISK=$(disk_of "$ESP_DEV");   ESP_PARTN=$(partn_of "$ESP_DEV")

actual=$(blockdev --getsize64 "$ROOT_DEV")
[ "$actual" = "$ROOT_SIZE" ] || fail "target partition size $actual does not match expected $ROOT_SIZE - refusing to format"
if findmnt -rn -S "$ROOT_DEV" >/dev/null; then fail "target partition is in use"; fi
medium_src=$(findmnt -rn -o SOURCE --target "$MEDIUM" || true)
[ "$(readlink -f "$medium_src")" != "$ROOT_DEV" ] || fail "target partition is the setup partition"

rtype=$(blkid -p -s TYPE -o value "$ROOT_DEV" 2>/dev/null || true)
rlabel=$(blkid -p -s LABEL -o value "$ROOT_DEV" 2>/dev/null || true)
case "$rtype:$rlabel" in
    exfat:CFROOT|ext4:CutefishOS|:) ;;
    *) fail "target partition contains '$rtype' ($rlabel), not the placeholder made by CutefishSetup - refusing to format" ;;
esac
[ "$(blkid -p -s TYPE -o value "$ESP_DEV")" = vfat ] || fail "EFI system partition is not FAT"

SQUASH="$MEDIUM/live/filesystem.squashfs"
[ -f "$SQUASH" ] || fail "$SQUASH missing"
say "Installing to $ROOT_DEV ($((ROOT_SIZE / 1073741824)) GB), boot loader on $ESP_DEV"

# ---------------------------------------------------------------- 3. format
step "Formatting the CutefishOS partition"
umount -R "$TARGET" 2>/dev/null || true
run sfdisk --no-reread --part-type "$ROOT_DISK" "$ROOT_PARTN" "$LINUX_GUID" || say "(could not change partition type, continuing)"
run sfdisk --no-reread --part-label "$ROOT_DISK" "$ROOT_PARTN" CutefishOS || true
run wipefs -a "$ROOT_DEV"
run mkfs.ext4 -F -q -L CutefishOS "$ROOT_DEV"
ROOT_UUID=$(blkid -s UUID -o value "$ROOT_DEV")
ESP_UUID=$(blkid -s UUID -o value "$ESP_DEV")
mkdir -p "$TARGET"
run mount "$ROOT_DEV" "$TARGET"

# ---------------------------------------------------------------- 4. copy
step "Copying the system files (the longest step)"
set +o pipefail
unsquashfs -f -percentage -d "$TARGET" "$SQUASH" 2>&3 |
    awk '/^ *[0-9]+%? *$/ { gsub(/[^0-9]/, ""); p = $0 + 0; if (p >= last + 5 || p == 100) { printf "  %d%%\n", p; fflush(); last = p } next } { print >"/dev/stderr" }' 2>&3
rc=${PIPESTATUS[0]}
set -o pipefail
[ "$rc" -eq 0 ] || fail "copying the system failed (unsquashfs exit $rc)"
[ -x "$TARGET/bin/bash" ] || fail "copy failed"
if ! ls "$TARGET"/boot/vmlinuz-* >/dev/null 2>&1; then
    for f in "$MEDIUM"/live/vmlinuz-* "$MEDIUM"/live/initrd.img-*; do run cp "$f" "$TARGET/boot/"; done
fi

mkdir -p "$TARGET/boot/efi"
run mount "$ESP_DEV" "$TARGET/boot/efi"
for d in dev sys; do
    run mount --rbind "/$d" "$TARGET/$d"
    run mount --make-rslave "$TARGET/$d"
done
run mount -t proc proc "$TARGET/proc"
run mount --bind /run "$TARGET/run"
printf '#!/bin/sh\nexit 101\n' >"$TARGET/usr/sbin/policy-rc.d"
chmod 755 "$TARGET/usr/sbin/policy-rc.d"

# ---------------------------------------------------------------- 5. configure
step "Configuring the system"
{
    echo "# <file system>  <mount point>  <type>  <options>  <dump>  <pass>"
    echo "UUID=$ROOT_UUID  /          ext4  errors=remount-ro  0  1"
    echo "UUID=$ESP_UUID  /boot/efi  vfat  umask=0077         0  1"
} >"$TARGET/etc/fstab"
if [ "$SWAP_MB" -gt 0 ]; then
    run fallocate -l "${SWAP_MB}M" "$TARGET/swapfile" || run dd if=/dev/zero of="$TARGET/swapfile" bs=1M count="$SWAP_MB"
    chmod 600 "$TARGET/swapfile"
    run mkswap "$TARGET/swapfile"
    echo "/swapfile  none  swap  sw  0  0" >>"$TARGET/etc/fstab"
fi

echo "$HOST" >"$TARGET/etc/hostname"
cat >"$TARGET/etc/hosts" <<EOF
127.0.0.1	localhost
127.0.1.1	$HOST
::1		localhost ip6-localhost ip6-loopback
ff02::1		ip6-allnodes
ff02::2		ip6-allrouters
EOF

if [ -f "$TARGET/usr/share/zoneinfo/$TZONE" ]; then
    ln -sf "/usr/share/zoneinfo/$TZONE" "$TARGET/etc/localtime"
    echo "$TZONE" >"$TARGET/etc/timezone"
else
    say "(unknown time zone $TZONE, using UTC)"
    ln -sf /usr/share/zoneinfo/Etc/UTC "$TARGET/etc/localtime"
    echo "Etc/UTC" >"$TARGET/etc/timezone"
fi
# Windows keeps the hardware clock in local time; do the same so the clocks agree.
printf '0.0 0 0.0\n0\nLOCAL\n' >"$TARGET/etc/adjtime"

if [ -f "$TARGET/etc/locale.gen" ]; then
    if grep -qE "^#? *${LOCALE//./\\.}( |$)" "$TARGET/etc/locale.gen"; then
        sed -i -E "s/^# *(${LOCALE//./\\.}( |$))/\1/" "$TARGET/etc/locale.gen"
    else
        echo "$LOCALE UTF-8" >>"$TARGET/etc/locale.gen"
    fi
    in_target locale-gen || say "(locale-gen failed, continuing)"
fi
# LANGUAGE too, like Cutefish's own installer: without it the desktop builds the language
# list from the region it guesses from the time zone (Africa/Cairo -> Arabic), and apps
# such as Chromium then start in that language, right-to-left.
LANG_CODE=${LOCALE%%.*}
printf 'LANG=%s\nLANGUAGE=%s:%s\nLC_MESSAGES=%s\n' "$LOCALE" "$LANG_CODE" "${LANG_CODE%%_*}" "$LOCALE" >"$TARGET/etc/locale.conf"
if [ ! -L "$TARGET/etc/default/locale" ]; then
    cp "$TARGET/etc/locale.conf" "$TARGET/etc/default/locale"
fi
if [ -f "$TARGET/etc/default/keyboard" ]; then
    sed -i -E "s/^XKBLAYOUT=.*/XKBLAYOUT=\"$KEYMAP\"/" "$TARGET/etc/default/keyboard"
    if [[ $KEYMAP == *,* ]]; then
        # Two layouts (e.g. English + Arabic): switch between them with Alt+Shift, like on Windows.
        if grep -q '^XKBOPTIONS=' "$TARGET/etc/default/keyboard"; then
            sed -i -E 's/^XKBOPTIONS=.*/XKBOPTIONS="grp:alt_shift_toggle"/' "$TARGET/etc/default/keyboard"
        else
            echo 'XKBOPTIONS="grp:alt_shift_toggle"' >>"$TARGET/etc/default/keyboard"
        fi
    fi
fi

: >"$TARGET/etc/machine-id"
rm -f "$TARGET/var/lib/dbus/machine-id"
ln -s /etc/machine-id "$TARGET/var/lib/dbus/machine-id" 2>/dev/null || true

# ---------------------------------------------------------------- 6. user
step "Creating user $USERNAME"
if chroot "$TARGET" getent passwd "$USERNAME" >/dev/null; then
    fail "user name '$USERNAME' is already used by the system; pick another one"
fi
in_target useradd -m -s /bin/bash -c "${FULLNAME:-$USERNAME}" "$USERNAME"
printf '%s:%s\n' "$USERNAME" "$PASSWORD" | chroot "$TARGET" chpasswd
PASSWORD=""
wipe_secret
for g in sudo adm audio video plugdev netdev lpadmin bluetooth scanner cdrom dip users render input; do
    if chroot "$TARGET" getent group "$g" >/dev/null; then in_target usermod -aG "$g" "$USERNAME"; fi
done
in_target passwd -l root || true
mkdir -p "$TARGET/var/lib/AccountsService/users"
printf '[User]\nLanguage=%s\nLanguages=%s;\nSystemAccount=false\n' "$LOCALE" "$LOCALE" \
    >"$TARGET/var/lib/AccountsService/users/$USERNAME"
chmod 600 "$TARGET/var/lib/AccountsService/users/$USERNAME"

# Remove live-only packages, but only if that removes nothing else.
safe_purge() {
    local want=() p
    for p in "$@"; do
        if chroot "$TARGET" dpkg-query -W -f='${db:Status-Status}' "$p" 2>/dev/null | grep -q '^installed$'; then want+=("$p"); fi
    done
    [ ${#want[@]} -gt 0 ] || return 0
    local sim
    sim=$(chroot "$TARGET" apt-get -s purge "${want[@]}" 2>/dev/null | awk '/^(Purg|Remv) /{print $2}' || true)
    for p in $sim; do
        if [[ " ${want[*]} " != *" $p "* ]]; then
            say "(keeping live tools: removing them would also remove $p)"
            return 0
        fi
    done
    in_target apt-get purge -y "${want[@]}" || say "(could not remove live tools, continuing)"
}
safe_purge live-boot live-boot-initramfs-tools live-config live-config-systemd live-tools cutefish-installer

# ---------------------------------------------------------------- 7. boot loader
step "Installing the boot loader (GRUB, with a Windows entry)"
espfree=$(df -Pm "$TARGET/boot/efi" | awk 'NR==2 {print $4}')
[ "${espfree:-0}" -ge 8 ] || fail "only ${espfree} MB free on the EFI system partition (need 8 MB)"

mkdir -p "$TARGET/tmp/cfpool"
for pkg in grub-efi-amd64 grub-efi-amd64-bin grub-common grub2-common ucf; do
    find "$MEDIUM/pool" -name "${pkg}_*.deb" -exec cp {} "$TARGET/tmp/cfpool/" \; 2>/dev/null || true
done
echo "grub-efi-amd64 grub2/update_nvram boolean false" | chroot "$TARGET" debconf-set-selections
echo "grub-efi-amd64 grub2/force_efi_extra_removable boolean false" | chroot "$TARGET" debconf-set-selections
if ! chroot "$TARGET" dpkg-query -W -f='${db:Status-Status}' grub-efi-amd64 2>/dev/null | grep -q '^installed$'; then
    if ls "$TARGET"/tmp/cfpool/grub-efi-amd64_*.deb >/dev/null 2>&1; then
        in_target bash -c 'apt-get install -y --no-download /tmp/cfpool/*.deb' ||
            in_target bash -c 'dpkg -i /tmp/cfpool/*.deb'
    else
        say "(grub-efi-amd64 package not on the ISO, using grub tools already present)"
    fi
fi
rm -rf "$TARGET/tmp/cfpool"

# Boot menu theme (files from grub-theme/ on the setup partition).
THEME_DIR=/boot/grub/themes/cutefish-setup
FONT_RANGE=0x20-0x7E,0xA0-0x17F,0x2010-0x2027,0x2190-0x2193

# The name GRUB knows a .pf2 font by: the NAME section right after the file header.
pf2_name() {
    [ "$(head -c 16 "$1" 2>/dev/null | tail -c 4)" = NAME ] || return 0
    tail -c +21 "$1" | head -c 200 | tr '\0' '\n' | head -n 1
}

install_theme() {
    local src="$SETUP/grub-theme" dst="$TARGET$THEME_DIR" f fallback
    [ -f "$src/theme.txt" ] || return 1
    rm -rf "$dst"
    mkdir -p "$dst/icons"
    cp "$src"/*.png "$src/theme.txt" "$dst/" || return 1
    sed -i 's/\r$//' "$dst/theme.txt"
    for f in "$dst"/icon-*.png; do
        [ -e "$f" ] && mv "$f" "$dst/icons/${f##*/icon-}"
    done
    fallback=$(pf2_name "$TARGET/usr/share/grub/unicode.pf2")
    : "${fallback:=Unifont Regular 16}"
    make_font() {   # placeholder, size, Inter style
        local out="$THEME_DIR/inter-${3,,}-$2.pf2" otf="/usr/share/fonts/opentype/inter/Inter-$3.otf" name=""
        if [ -f "$TARGET$otf" ] && in_target grub-mkfont -s "$2" -r "$FONT_RANGE" -o "$out" "$otf"; then
            name=$(pf2_name "$TARGET$out")
        fi
        [ -n "$name" ] || { rm -f "$TARGET$out"; name=$fallback; }
        sed -i "s|@$1@|$name|" "$dst/theme.txt"
    }
    make_font TITLE_FONT 30 SemiBold
    make_font ITEM_FONT 20 Medium
    make_font ITEM_BOLD_FONT 20 SemiBold
    make_font SMALL_FONT 16 Regular
    make_font HINT_FONT 14 Regular
    ! grep -q '@[A-Z_]*_FONT@' "$dst/theme.txt"
}

mkdir -p "$TARGET/etc/default/grub.d"
cat >"$TARGET/etc/default/grub.d/zz-cutefish-setup.cfg" <<'EOF'
GRUB_DISTRIBUTOR="CutefishOS"
GRUB_TIMEOUT=5
GRUB_TIMEOUT_STYLE=menu
GRUB_DISABLE_OS_PROBER=true
GRUB_DISABLE_RECOVERY=true
GRUB_TERMINAL_OUTPUT=gfxterm
GRUB_GFXMODE=1920x1080,auto
EOF
if install_theme; then
    echo "GRUB_THEME=\"$THEME_DIR/theme.txt\"" >>"$TARGET/etc/default/grub.d/zz-cutefish-setup.cfg"
else
    say "(could not set up the boot menu theme, using the plain menu)"
fi

# Windows right below CutefishOS. Debian's 30_uefi-firmware adds the firmware settings entry.
cat >"$TARGET/etc/grub.d/11_windows" <<EOF
#!/bin/sh
exec tail -n +3 \$0
menuentry 'Windows' --class windows --class os {
	insmod part_gpt
	insmod fat
	insmod chain
	search --no-floppy --fs-uuid --set=root $ESP_UUID
	chainloader /EFI/Microsoft/Boot/bootmgfw.efi
}
EOF
chmod 755 "$TARGET/etc/grub.d/11_windows"

in_target update-initramfs -u -k all
SB_OPT=--uefi-secure-boot
[ -f "$TARGET/usr/lib/shim/shimx64.efi.signed" ] || [ -f "$TARGET/usr/lib/shim/shimx64.efi" ] || SB_OPT=--no-uefi-secure-boot
in_target grub-install --target=x86_64-efi --efi-directory=/boot/efi --bootloader-id=debian \
    --no-nvram --recheck "$SB_OPT"
in_target update-grub

LOADER='\EFI\debian\shimx64.efi'
[ -f "$TARGET/boot/efi/EFI/debian/shimx64.efi" ] || LOADER='\EFI\debian\grubx64.efi'
[ -f "$TARGET/boot/efi/EFI/debian/${LOADER##*\\}" ] || fail "boot loader files were not written to the EFI partition"

delete_boot_entries() {
    local line num label want
    efibootmgr 2>/dev/null | while IFS= read -r line; do
        [[ $line =~ ^Boot([0-9A-Fa-f]{4})\*?[[:space:]](.*)$ ]] || continue
        num=${BASH_REMATCH[1]}
        label=${BASH_REMATCH[2]%%$'\t'*}
        label=${label#"${label%%[![:space:]]*}"}
        label=${label%"${label##*[![:space:]]}"}
        for want in "$@"; do
            if [ "$label" = "$want" ]; then run efibootmgr -q -b "$num" -B || true; fi
        done
    done
}
delete_boot_entries "CutefishOS" "CutefishOS Setup" "debian"
run efibootmgr -q -c -d "$ESP_DISK" -p "$ESP_PARTN" -L "CutefishOS" -l "$LOADER"

# ---------------------------------------------------------------- 8. finish
step "Finishing"
rm -f "$TARGET/usr/sbin/policy-rc.d"
in_target apt-get clean || true
echo "SUCCESS $(date -Is)" >"$STATUS_FILE"
cp "$LOG" "$TARGET/var/log/cutefish-install.log" 2>/dev/null || true
cleanup
trap - ERR

say ""
say "============================================================"
say "  CutefishOS is installed."
say "  After the restart a menu lets you choose CutefishOS or Windows."
say "  Log in as: $USERNAME"
say "============================================================"
for i in 15 14 13 12 11 10 9 8 7 6 5 4 3 2 1; do
    printf '\rRestarting in %2d seconds... ' "$i"
    sleep 1
done
echo
restart_now
