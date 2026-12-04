#!/bin/bash
# Trackpad Switch for Mac: the trackpad follows the KVM (the PC runs the matching TrackpadSwitch.exe).
#
#   Install or update:  bash install-trackpad-switch.sh
#   Remove:             bash install-trackpad-switch.sh uninstall
#
# It installs a small background app (so macOS can ask you for Bluetooth access), which checks about once a second
# whether the KVM is on this Mac. When the KVM arrives it pairs the trackpad here; when it leaves, it lets it go.

TRACKPAD="aa-bb-cc-dd-ee-ff"   # your Magic Trackpad
KVM_VENDOR=6121                # 0x17E9: the Plugable (DisplayLink) dock, which the KVM moves between the computers

LABEL="local.trackpadswitch"
DIR="$HOME/Library/Application Support/TrackpadSwitch"
APP="$HOME/Applications/Trackpad Switch.app"
AGENT="$HOME/Library/LaunchAgents/$LABEL.plist"

write_tick() {
cat > "$1" <<'TICK'
#!/bin/bash
# Called about once a second by Trackpad Switch.app.
DIR="$HOME/Library/Application Support/TrackpadSwitch"
. "$DIR/config"   # TRACKPAD, KVM_VENDOR, BLUEUTIL
here=unknown; away=0; want=0; last=0; grace=0; tries=0; next=0
[ -f "$DIR/state" ] && . "$DIR/state"
now=$(date +%s)

log() { echo "$(date '+%Y-%m-%d %H:%M:%S') $*" >> "$DIR/log.txt"; }
blue() { perl -e 'alarm shift; exec @ARGV' 15 "$BLUEUTIL" "$@" 2>> "$DIR/log.txt"; }   # never hang for more than 15 s
connected() { [ "$(blue --is-connected "$TRACKPAD")" = 1 ]; }

usb=$(ioreg -p IOUSB -l -w0)
present=0; echo "$usb" | grep -q "\"idVendor\" = $KVM_VENDOR\$" && present=1
cable=0;   echo "$usb" | grep -q '"idProduct" = 804$' && cable=1        # trackpad plugged in by cable

# A long gap means the Mac just woke up: USB devices come back one by one, so don't let go of the trackpad yet.
[ "$last" -gt 0 ] && [ $((now - last)) -gt 8 ] && grace=$((now + 15))

if [ $present = 1 ]; then
  away=0
  if [ "$here" != 1 ]; then here=1; want=1; tries=0; next=0; log "KVM arrived"; fi
else
  away=$((away + 1))
  if [ "$here" = unknown ]; then here=0; fi
  if [ "$here" = 1 ] && [ $away -ge 2 ] && [ "$now" -ge "$grace" ]; then
    here=0; want=0; log "KVM left"
    blue --unpair "$TRACKPAD"; log "trackpad released (exit $?)"
  fi
fi

if [ "$want" = 1 ] && [ $present = 1 ] && [ "$now" -ge "$next" ]; then   # never chase the trackpad while the PC has the KVM
  if [ $cable = 1 ]; then want=0; log "trackpad is on a cable"
  elif connected; then want=0; log "trackpad connected"
  else
    blue --unpair "$TRACKPAD" > /dev/null 2>&1   # clear any old pairing the trackpad no longer honours
    blue --pair "$TRACKPAD" > /dev/null; code=$?
    [ $code = 134 ] && log "macOS blocked Bluetooth: allow Trackpad Switch in System Settings > Privacy & Security > Bluetooth"
    [ $code = 0 ] && { sleep 1; blue --connect "$TRACKPAD" > /dev/null; }
    if connected; then want=0; log "trackpad connected"
    else
      tries=$((tries + 1)); log "not yet (attempt $tries, exit $code)"
      # Retry quickly while the PC may still be letting go, then only once a minute.
      if [ $tries -lt 20 ]; then next=0; else next=$(($(date +%s) + 60)); fi
    fi
  fi
fi

printf 'here=%s\naway=%s\nwant=%s\nlast=%s\ngrace=%s\ntries=%s\nnext=%s\n' \
  "$here" "$away" "$want" "$(date +%s)" "$grace" "$tries" "$next" > "$DIR/state"
TICK
chmod +x "$1"
}

stop_app() {
  launchctl bootout "gui/$(id -u)/$LABEL" 2> /dev/null
  pkill -f "Trackpad Switch.app/Contents/MacOS" 2> /dev/null
}

# For testing the logic without installing: bash install-trackpad-switch.sh write-tick <file>
if [ "$1" = write-tick ]; then write_tick "$2"; exit 0; fi

if [ "$(uname)" != Darwin ]; then echo "Run this on the Mac."; exit 1; fi

if [ "$1" = uninstall ]; then
  stop_app
  rm -f "$AGENT"
  rm -rf "$APP" "$DIR"
  echo "Trackpad Switch was removed."
  exit 0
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
printf 'TRACKPAD="%s"\nKVM_VENDOR=%s\nBLUEUTIL="%s"\n' "$TRACKPAD" "$KVM_VENDOR" "$BLUEUTIL" > "$DIR/config"
rm -f "$DIR/state"
write_tick "$DIR/tick.sh"

rm -rf "$APP"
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
codesign --force --sign - "$APP" || { echo "Couldn't sign the background app."; exit 1; }

cat > "$AGENT" <<PLIST_END
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>$LABEL</string>
  <key>ProgramArguments</key><array><string>/usr/bin/open</string><string>-g</string><string>$APP</string></array>
  <key>RunAtLoad</key><true/>
</dict></plist>
PLIST_END
launchctl bootstrap "gui/$(id -u)" "$AGENT" || open -g "$APP"

echo
echo "Trackpad Switch is running and will start when you log in."
echo "If macOS asks whether it can use Bluetooth, click Allow."
echo "Log: $DIR/log.txt"
