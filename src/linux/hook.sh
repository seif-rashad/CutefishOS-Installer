#!/bin/sh
# CutefishOS Setup - live-config hook.
# live-config copies this file to /tmp and runs it during live boot
# (kernel option hooks=file:///run/live/medium/cutefish-setup/hook.sh).
# It only queues the installer as a service on tty1 and returns at once.

MED=""
for m in /run/live/medium /lib/live/mount/medium; do
    if [ -f "$m/cutefish-setup/install.sh" ]; then MED="$m"; break; fi
done
[ -n "$MED" ] || exit 0

systemd-run --no-block --unit=cutefish-autoinstall \
    --description="CutefishOS automatic installer" \
    -p StandardInput=tty -p StandardOutput=tty -p StandardError=tty \
    -p TTYPath=/dev/tty1 -p TTYReset=yes -p TTYVHangup=yes \
    /bin/bash "$MED/cutefish-setup/install.sh" "$MED" || true
exit 0
