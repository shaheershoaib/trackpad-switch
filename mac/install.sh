#!/bin/bash
# Trackpad Switch for Mac: your Magic Trackpad follows your KVM switch over Bluetooth.
#
#   Install:  use the command shown by Trackpad Switch on the PC, or
#             bash install.sh <trackpad's Bluetooth address> <USB vendor:product of something the KVM moves>
#             e.g. bash install.sh aa-bb-cc-dd-ee-ff 17e9:600b
#   Update:   bash install.sh             (keeps your settings)
#   Remove:   bash install.sh uninstall
#
# It installs a small background app (so macOS can ask you for Bluetooth access), which checks about once a second
# whether the KVM is on this Mac. When the KVM arrives it pairs the trackpad here; when it leaves, it lets it go.

LABEL="local.trackpadswitch"
DIR="$HOME/Library/Application Support/TrackpadSwitch"
APP="$HOME/Applications/Trackpad Switch.app"
AGENT="$HOME/Library/LaunchAgents/$LABEL.plist"
OLD_STATUS_AGENT="$HOME/Library/LaunchAgents/$LABEL.status.plist"   # the status page for the PC (858d2bc), removed

write_tick() {
cat > "$1" <<'TICK'
#!/bin/bash
# Called about once a second by Trackpad Switch.app.
DIR="$HOME/Library/Application Support/TrackpadSwitch"
. "$DIR/config"   # TRACKPAD, KVM_VENDOR, KVM_PRODUCT, BLUEUTIL
here=unknown; away=0; want=0; last=0; grace=0; tries=0; next=0; nextawake=0; awakeend=0; settle=0
[ -f "$DIR/state" ] && . "$DIR/state"
now=$(date +%s)

log() { echo "$(date '+%Y-%m-%d %H:%M:%S') $*" >> "$DIR/log.txt"; }
blue() { perl -e 'alarm shift; exec @ARGV' 15 "$BLUEUTIL" "$@" 2>> "$DIR/log.txt"; }   # never hang for more than 15 s
connected() { [ "$(blue --is-connected "$TRACKPAD")" = 1 ]; }
notify() { osascript -e "display notification \"$1\" with title \"Trackpad Switch\"" > /dev/null 2>&1; log "told the user: $1"; }

# Held while pairing or unpairing. Other apps that change Bluetooth on this Mac (for example one that turns it off and on
# to move a keyboard) take the same lock first, since a restart in the middle of an unpair undoes it. Keep the name.
LOCK="${BT_LOCK:-/tmp/bluetooth-busy.$(id -u)}"; locked=0
lock() {   # wait up to $1 s; a lock older than 2 minutes was left by a tick that was killed
  local i=0
  until mkdir "$LOCK" 2> /dev/null; do
    if [ -n "$(find "$LOCK" -maxdepth 0 -mmin +2 2> /dev/null)" ]; then rmdir "$LOCK" 2> /dev/null || return 1; continue; fi
    [ $i -ge $(($1 * 4)) ] && return 1
    sleep 0.25; i=$((i + 1))
  done
  locked=1
}
unlock() { [ $locked = 1 ] && rmdir "$LOCK" 2> /dev/null; locked=0; }
trap unlock EXIT

usb=$(ioreg -p IOUSB -l -w0)
has_usb() {   # vendor and product of one connected device; an empty product matches any
  echo "$usb" | awk -v v="$1" -v p="$2" '
    /\+-o / { a = ""; b = "" }
    /"idVendor" = / { a = $NF }
    /"idProduct" = / { b = $NF }
    a == v && (p == "" || b == p) { found = 1 }
    END { exit !found }'
}
present=0; has_usb "$KVM_VENDOR" "$KVM_PRODUCT" && present=1
cable=0; { has_usb 1452 804 || has_usb 1452 613; } && cable=1   # Magic Trackpad plugged in by cable (USB-C or Lightning)

# A long gap means the Mac just woke up: USB devices come back one by one, so don't let go of the trackpad yet.
[ "$last" -gt 0 ] && [ $((now - last)) -gt 8 ] && grace=$((now + 15))
[ "$last" -gt 0 ] && [ $((now - last)) -gt 60 ] && log "no ticks for $((now - last)) s (asleep, restarted, or the app had stopped)"
# After a restart the KVM's screens and USB devices can take minutes to appear (147 s after boot on 2026-12-04, when an
# early release left the trackpad with no taker and it stopped answering until it was woken), so wait 3 minutes.
boot=$(sysctl -n kern.boottime | sed 's/^{ sec = \([0-9]*\),.*/\1/')
[ "$last" -gt 0 ] && [ "$last" -lt "$boot" ] && grace=$((now + 180))

if [ $present = 1 ]; then
  away=0
  if [ "$here" != 1 ]; then here=1; want=1; tries=0; next=0; nextawake=0; log "KVM arrived"; fi
else
  away=$((away + 1))
  if [ "$here" = unknown ]; then here=0; fi
  if [ "$here" = 1 ] && [ $away -ge 2 ] && [ "$now" -ge "$grace" ]; then
    here=0; want=0; log "KVM left"
    lock 15 || log "Bluetooth stayed busy for 15 s; releasing the trackpad anyway"
    blue --unpair "$TRACKPAD"; log "trackpad released (exit $?)"
    # The release only finishes once the trackpad's connection has closed (0.1-0.8 s); a Bluetooth restart before that
    # undoes it, and macOS reconnects the trackpad here. So keep the lock until then.
    for _ in 1 2 3 4 5 6; do connected || break; sleep 0.5; done; sleep 0.5
    unlock
    nextawake=$((now + 25)); awakeend=$((now + 600))
  fi
fi

# A released trackpad that nobody takes stops answering after 33-64 s (the KVM went to a computer that's off, asleep,
# restarting or crashed). So 25 s after the release, try to pair it once: if that works nobody had it, so hold it 3 s, let it
# go again, and repeat for up to 10 minutes. If it fails, another computer has it. Stops at once if the KVM comes back.
if [ "$nextawake" -gt 0 ] && [ $present = 0 ] && [ "$now" -ge "$nextawake" ]; then
  if [ "$now" -ge "$awakeend" ]; then nextawake=0; log "stopped keeping the trackpad awake after 10 minutes"
  elif lock 3; then
    if blue --pair "$TRACKPAD" > /dev/null; then
      sleep 3
      usb=$(ioreg -p IOUSB -l -w0)
      if has_usb "$KVM_VENDOR" "$KVM_PRODUCT"; then   # the KVM came back meanwhile (00:25:22 on 2026-12-07): keep it
        blue --connect "$TRACKPAD" > /dev/null; nextawake=0; log "the KVM came back during the keep-awake round: keeping the trackpad"
      else
        blue --unpair "$TRACKPAD"; log "nobody took the trackpad; keeping it awake"
        for _ in 1 2 3 4 5 6; do connected || break; sleep 0.5; done; sleep 0.5
        nextawake=$(($(date +%s) + 25))
      fi
    else
      nextawake=0; log "another computer has the trackpad"
    fi
    unlock
  fi
fi

# It can end a new connection itself a moment later (2026-12-07 00:24:21: 0.4 s after connecting, and nothing tried again,
# so the user had no trackpad). So for 15 s after it connects, check that it's still here, and if not, pair it again. Not
# after that: a trackpad switched off later isn't chased.
if [ "$want" = 0 ] && [ $present = 1 ] && [ "$now" -lt "$settle" ] && ! connected; then
  want=1; next=0; settle=0; log "the trackpad dropped right after connecting; trying again"
fi

if [ "$want" = 1 ] && [ $present = 1 ] && [ "$now" -ge "$next" ]; then   # never chase the trackpad while the KVM is away
  if [ $cable = 1 ]; then want=0; log "trackpad is on a cable"
  elif connected; then want=0; settle=$((now + 15)); log "trackpad connected"
  elif ! lock 3; then log "Bluetooth is busy (another app is changing it), trying again shortly"
  else
    blue --unpair "$TRACKPAD" > /dev/null 2>&1   # clear any old pairing the trackpad no longer honours
    blue --pair "$TRACKPAD" > /dev/null; code=$?
    [ $code = 134 ] && log "macOS blocked Bluetooth: allow Trackpad Switch in System Settings > Privacy & Security > Bluetooth"
    [ $code = 0 ] && { sleep 1; blue --connect "$TRACKPAD" > /dev/null; }
    if connected; then want=0; settle=$(($(date +%s) + 15)); log "trackpad connected"
    else
      tries=$((tries + 1)); log "not yet (attempt $tries, exit $code)"
      # By now it has usually stopped answering (it does when nobody takes it for about a minute), and only a click or its
      # power switch wakes it. Say so once per arrival.
      [ $tries = 4 ] && notify "The trackpad isn't answering. Click it, or switch it off and on."
      # Retry quickly while the other computer may still be letting go, then only once a minute.
      if [ $tries -lt 20 ]; then next=0; else next=$(($(date +%s) + 60)); fi
    fi
    unlock
  fi
fi

printf 'here=%s\naway=%s\nwant=%s\nlast=%s\ngrace=%s\ntries=%s\nnext=%s\nnextawake=%s\nawakeend=%s\nsettle=%s\n' \
  "$here" "$away" "$want" "$(date +%s)" "$grace" "$tries" "$next" "$nextawake" "$awakeend" "$settle" > "$DIR/state"
TICK
chmod +x "$1"
}

stop_app() {
  launchctl bootout "gui/$(id -u)/$LABEL" 2> /dev/null
  launchctl bootout "gui/$(id -u)/$LABEL.status" 2> /dev/null
  pkill -f "Trackpad Switch.app/Contents/MacOS" 2> /dev/null
}

# For testing the logic without installing: bash install.sh write-tick <file>
if [ "$1" = write-tick ]; then write_tick "$2"; exit 0; fi

if [ "$(uname)" != Darwin ]; then echo "Run this on the Mac."; exit 1; fi

if [ "$1" = uninstall ]; then
  stop_app
  rm -f "$AGENT" "$OLD_STATUS_AGENT"
  rm -rf "$APP" "$DIR"
  echo "Trackpad Switch was removed."
  exit 0
fi

TRACKPAD=""; KVM_VENDOR=""; KVM_PRODUCT=""
[ -f "$DIR/config" ] && . "$DIR/config"
if [ $# -gt 0 ]; then
  address='^([0-9a-fA-F]{2}[-:]){5}[0-9a-fA-F]{2}$'; usb_id='^[0-9a-fA-F]{4}:[0-9a-fA-F]{4}$'
  if ! [[ "$1" =~ $address && "$2" =~ $usb_id ]]; then
    echo "Expected a Bluetooth address and a USB vendor:product, e.g. aa-bb-cc-dd-ee-ff 17e9:600b"; exit 64
  fi
  TRACKPAD="$1"; KVM_VENDOR=$((16#${2%%:*})); KVM_PRODUCT=$((16#${2##*:}))
fi
if [ -z "$TRACKPAD" ] || [ -z "$KVM_VENDOR" ]; then
  echo "Run Trackpad Switch on the PC first: its setup window shows the command to paste here."; exit 64
fi

BLUEUTIL=""
for p in /opt/homebrew/bin/blueutil /usr/local/bin/blueutil; do [ -x "$p" ] && BLUEUTIL="$p" && break; done
if [ -z "$BLUEUTIL" ]; then
  BREW=""
  for p in /opt/homebrew/bin/brew /usr/local/bin/brew; do [ -x "$p" ] && BREW="$p" && break; done
  if [ -z "$BREW" ]; then echo "Homebrew isn't installed. Install it from https://brew.sh, then run this again."; exit 1; fi
  echo "Installing blueutil (the Bluetooth command-line tool) with Homebrew…"
  "$BREW" install blueutil || { echo "Homebrew couldn't install blueutil."; exit 1; }
  BLUEUTIL="$(dirname "$BREW")/blueutil"
fi

stop_app
mkdir -p "$DIR" "$HOME/Applications" "$HOME/Library/LaunchAgents"
printf 'TRACKPAD="%s"\nKVM_VENDOR=%s\nKVM_PRODUCT=%s\nBLUEUTIL="%s"\n' "$TRACKPAD" "$KVM_VENDOR" "$KVM_PRODUCT" "$BLUEUTIL" > "$DIR/config"
rm -f "$DIR/state" "$DIR/status.py" "$OLD_STATUS_AGENT"
write_tick "$DIR/tick.sh"

# An update keeps the background app as it is, so macOS doesn't ask for Bluetooth access again.
if [ ! -d "$APP" ]; then
osacompile -s -o "$APP" \
  -e 'on idle' \
  -e 'try' \
  -e 'do shell script quoted form of ((POSIX path of (path to home folder)) & "Library/Application Support/TrackpadSwitch/tick.sh")' \
  -e 'end try' \
  -e 'return 1' \
  -e 'end idle' || { echo "Couldn't build the background app."; exit 1; }
PLIST="$APP/Contents/Info.plist"
plutil -replace CFBundleIdentifier -string "$LABEL" "$PLIST"
plutil -replace LSUIElement -bool true "$PLIST"
plutil -replace NSBluetoothAlwaysUsageDescription -string "Connects your trackpad to this Mac when the KVM switches to it." "$PLIST"
xattr -cr "$APP"
codesign --force --sign - "$APP" || { echo "Couldn't sign the background app."; rm -rf "$APP"; exit 1; }
fi

# Opened at login and again every minute, which starts the app if it has stopped and does nothing while it runs.
cat > "$AGENT" <<PLIST_END
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>$LABEL</string>
  <key>ProgramArguments</key><array><string>/usr/bin/open</string><string>-g</string><string>$APP</string></array>
  <key>RunAtLoad</key><true/>
  <key>StartInterval</key><integer>60</integer>
</dict></plist>
PLIST_END
launchctl bootstrap "gui/$(id -u)" "$AGENT" || open -g "$APP"

echo
echo "Trackpad Switch is running. It starts when you log in, and again within a minute if it stops."
echo "If macOS asks whether it can use Bluetooth, click Allow."
echo "Log: $DIR/log.txt"
