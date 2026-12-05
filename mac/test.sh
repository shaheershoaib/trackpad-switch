#!/bin/bash
# Tests the switching logic with stand-ins for ioreg and blueutil, in a temporary folder. Changes nothing on this computer.
INSTALL="$(cd "$(dirname "$0")" && pwd)/install.sh"
T=$(mktemp -d); export HOME="$T/home"; export SIM="$T/sim"
D="$HOME/Library/Application Support/TrackpadSwitch"; mkdir -p "$D" "$T/bin" "$SIM"
bash "$INSTALL" write-tick "$D/tick.sh"
cat > "$T/bin/ioreg" <<'E'
#!/bin/bash
device() { printf '  | +-o %s  <class IOUSBHostDevice>\n  | |   "idProduct" = %s\n  | |   "idVendor" = %s\n' "$1" "$2" "$3"; }
device "Apple keyboard" 1 1452
device "Same vendor, other product" 999 6121
device "Other vendor, same product" 24587 1234
[ -f "$SIM/kvm" ] && device "Dock" 24587 6121
[ -f "$SIM/cable" ] && device "Magic Trackpad" 804 1452
[ -f "$SIM/kbcable" ] && device "HHKB" 16404 51966
exit 0
E
cat > "$T/bin/blueutil" <<'E'
#!/bin/bash
echo "$*" >> "$SIM/calls"
if [ "$1" = -p ]; then   # Bluetooth power: turning it off drops the keyboard; "power-stuck" makes one "on" fail
  # Like macOS, a restart that cuts off an unpair still in progress keeps the link key, and the trackpad comes back.
  case "$2" in
    0) rm -f "$SIM/power-on" "$SIM/kb"; [ -f "$SIM/unpairing" ] && { rm "$SIM/unpairing"; touch "$SIM/restored"; } ;;
    1) if [ -f "$SIM/power-stuck" ]; then rm "$SIM/power-stuck"
       else touch "$SIM/power-on"; [ -f "$SIM/restored" ] && { rm "$SIM/restored"; touch "$SIM/connected" "$SIM/paired"; }; fi ;;
    *) [ -f "$SIM/power-on" ] && echo 1 || echo 0 ;;
  esac; exit 0
fi
if [ "$2" = 11-22-33-44-55-66 ]; then   # the keyboard
  [ "$1" = --is-connected ] && { [ -f "$SIM/kb" ] && echo 1 || echo 0; }; exit 0
fi
case "$1" in
  --is-connected) rm -f "$SIM/unpairing"; [ -f "$SIM/connected" ] && echo 1 || echo 0 ;;   # by now the unpair is done
  --unpair) rm -f "$SIM/connected" "$SIM/paired"; touch "$SIM/unpairing" ;;
  --pair) [ -f "$SIM/pc-has-it" ] && exit 1; touch "$SIM/paired" ;;
  --connect) [ -f "$SIM/paired" ] && touch "$SIM/connected" || exit 1 ;;
esac
E
printf '#!/bin/bash\necho "{ sec = $(cat "$SIM/boot" 2> /dev/null || echo 0), usec = 0 }"\n' > "$T/bin/sysctl"   # boot time
chmod +x "$T/bin/"*; export PATH="$T/bin:$PATH"
printf 'TRACKPAD="aa-bb-cc-dd-ee-ff"\nKVM_VENDOR=6121\nKVM_PRODUCT=24587\nBLUEUTIL="%s"\n' "$T/bin/blueutil" > "$D/config"
tick() { for _ in $(seq "$1"); do "$D/tick.sh"; done; }
setstate() { perl -pi -e "s/^$1=.*/$1=$2/" "$D/state"; }
fails=0
check() { if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; fails=$((fails+1)); fi; }

tick 3
check "starts away: does nothing"               '[ ! -f "$SIM/calls" ]'
touch "$SIM/kvm" "$SIM/pc-has-it"; tick 3
check "KVM arrives, PC still has it: keeps trying" '[ ! -f "$SIM/connected" ] && grep -q "attempt 3" "$D/log.txt"'
rm "$SIM/kvm"; : > "$SIM/calls"; tick 1
check "KVM leaves mid-retry: stops trying"      '! grep -q -- "--pair" "$SIM/calls"'
touch "$SIM/kvm"
rm "$SIM/pc-has-it"; tick 1
check "PC lets go: connects"                    '[ -f "$SIM/connected" ]'
: > "$SIM/calls"; tick 3
check "settled: leaves Bluetooth alone"         '[ ! -s "$SIM/calls" ]'
rm "$SIM/kvm"; tick 1
check "one missed check: keeps the trackpad"    '[ -f "$SIM/connected" ]'
tick 1
check "KVM really left: releases it"            '[ ! -f "$SIM/connected" ]'
: > "$SIM/calls"; tick 2
check "stays released while away"               '[ ! -s "$SIM/calls" ]'
touch "$SIM/kvm"; tick 1
check "KVM returns: connects again"             '[ -f "$SIM/connected" ]'
setstate last 1000; rm "$SIM/kvm"; tick 3
check "just woke from sleep: doesn't let go"    '[ -f "$SIM/connected" ]'
check "long gap between ticks: logged"          'grep -q "no ticks for" "$D/log.txt"'
touch "$SIM/kvm"; tick 1; echo $(($(date +%s) - 5)) > "$SIM/boot"; setstate last 1000; rm "$SIM/kvm"; tick 3; rm "$SIM/boot"
check "just restarted: waits 3 minutes"         '[ -f "$SIM/connected" ] && [ $(sed -n "s/^grace=//p" "$D/state") -ge $(($(date +%s) + 170)) ]'
touch "$SIM/kvm"; tick 1; setstate grace 0; rm "$SIM/kvm"; tick 2
touch "$SIM/kvm" "$SIM/cable"; : > "$SIM/calls"; tick 2
check "trackpad on a cable: doesn't pair"       '! grep -q -- "--pair" "$SIM/calls"'

# The HHKB: sent to the other computer when the KVM leaves, unless it was on its cable.
echo 'KEYBOARD="11-22-33-44-55-66"' >> "$D/config"
touch "$SIM/power-on" "$SIM/power-stuck"
rm "$SIM/cable"; touch "$SIM/kb" "$SIM/connected"; tick 1; rm "$SIM/kvm"; tick 2
check "KVM leaves: sends the keyboard away"     '[ ! -f "$SIM/kb" ]'
check "restart doesn't bring the trackpad back" '[ ! -f "$SIM/connected" ]'
check "Bluetooth always comes back on"          '[ -f "$SIM/power-on" ] && [ $(grep -c -- "^-p 1" "$SIM/calls") -ge 2 ]'
touch "$SIM/kb"; tick 1
check "keyboard back at once: waits a little"  '[ -f "$SIM/kb" ]'
setstate nextdrop 0; tick 1
check "keyboard back later: sends it again"     '[ ! -f "$SIM/kb" ]'
touch "$SIM/kb"; setstate nextdrop 0; tick 1; touch "$SIM/kb"; setstate nextdrop 0; tick 1
check "keyboard: at most 3 times per departure" '[ -f "$SIM/kb" ] && [ $(grep -c "keyboard sent" "$D/log.txt") = 3 ]'
rm "$SIM/kb"; tick 1; setstate kbseen 1000; setstate nextdrop 0; touch "$SIM/kb"; tick 1; setstate nextdrop 0; tick 1
check "turned on much later: sent away again"   '[ ! -f "$SIM/kb" ] && [ $(grep -c "keyboard sent" "$D/log.txt") = 4 ]'
touch "$SIM/kvm"; rm -f "$SIM/kb"; tick 1; setstate cabled 0; rm "$SIM/kvm"; tick 3; touch "$SIM/kb"; : > "$SIM/calls"; tick 1
check "keyboard arrives before the KVM: kept"   '[ -f "$SIM/kb" ] && ! grep -q -- "^-p 0" "$SIM/calls"'
touch "$SIM/kvm" "$SIM/kbcable"; tick 1; rm "$SIM/kvm" "$SIM/kbcable"; : > "$SIM/calls"; tick 2
check "keyboard on its cable: left alone"       '! grep -q -- "^-p 0" "$SIM/calls"'

# The installer's own argument checks, with "uname" pretending this is a Mac and Homebrew out of reach.
printf '#!/bin/bash\necho Darwin\n' > "$T/bin/uname"; chmod +x "$T/bin/uname"
check "installer rejects a bad address"         '! bash "$INSTALL" nonsense 17e9:600b > "$T/out" && grep -q Expected "$T/out"'
check "installer rejects a bad USB device"      '! bash "$INSTALL" aa-bb-cc-dd-ee-ff dock > "$T/out" && grep -q Expected "$T/out"'
rm "$D/config"
check "installer without settings explains itself" '! bash "$INSTALL" > "$T/out" && grep -q "on the PC first" "$T/out"'
check "works when piped through bash -c"        '! bash -c "$(cat "$INSTALL")" trackpad-switch nonsense 17e9:600b > "$T/out" && grep -q Expected "$T/out"'

[ $fails = 0 ] || { echo "--- log"; cat "$D/log.txt"; }
echo "$fails failed"
rm -rf "$T"
exit $fails
