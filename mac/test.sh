#!/bin/bash
# Tests the switching logic with stand-ins for ioreg and blueutil, in a temporary folder. Changes nothing on this computer.
INSTALL="$(cd "$(dirname "$0")" && pwd)/install.sh"
T=$(mktemp -d); export HOME="$T/home"; export SIM="$T/sim"; export BT_LOCK="$T/lock"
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
exit 0
E
cat > "$T/bin/blueutil" <<'E'
#!/bin/bash
echo "$* $([ -d "$BT_LOCK" ] && echo locked)" >> "$SIM/calls"   # notes whether the Bluetooth lock was held
case "$1" in
  --is-connected) rm -f "$SIM/unpairing"; [ -f "$SIM/connected" ] && echo 1 || echo 0 ;;   # by now the unpair is done
  --unpair) rm -f "$SIM/connected" "$SIM/paired"; touch "$SIM/unpairing" ;;
  --pair) [ -f "$SIM/pc-has-it" ] && exit 1; touch "$SIM/paired"; [ ! -f "$SIM/kvm-during-round" ] || touch "$SIM/kvm" ;;
  --connect) [ -f "$SIM/paired" ] && touch "$SIM/connected" || exit 1 ;;
esac
E
printf '#!/bin/bash\necho "{ sec = $(cat "$SIM/boot" 2> /dev/null || echo 0), usec = 0 }"\n' > "$T/bin/sysctl"   # boot time
printf '#!/bin/bash\necho "$*" >> "$SIM/notes"\n' > "$T/bin/osascript"   # notifications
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
# 2026-12-07 00:24:21: it connected, then ended the connection itself 0.4 s later, and nothing tried again.
rm "$SIM/connected"; tick 1
check "drops right after connecting: pairs again" '[ -f "$SIM/connected" ] && grep -q "dropped right after connecting" "$D/log.txt"'
: > "$SIM/calls"; tick 3
check "settled: no more pairing"                '! grep -qE -- "--(pair|unpair|connect) " "$SIM/calls"'
setstate settle 1; : > "$SIM/calls"; tick 2
check "after 15 s: leaves Bluetooth alone"      '[ ! -s "$SIM/calls" ]'
rm "$SIM/connected"; tick 1
check "switched off much later: not chased"     '[ ! -f "$SIM/connected" ] && [ ! -s "$SIM/calls" ]'
touch "$SIM/connected"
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

# The Bluetooth lock shared with other apps that change Bluetooth (one that restarts it to move a keyboard).
rm "$SIM/cable" "$SIM/kvm"; setstate grace 0; tick 2
mkdir "$BT_LOCK"; touch "$SIM/kvm"; : > "$SIM/calls"; tick 1
check "Bluetooth busy: doesn't pair"            '! grep -q -- "--pair" "$SIM/calls" && grep -q "busy" "$D/log.txt"'
check "Bluetooth busy: leaves the other's lock" '[ -d "$BT_LOCK" ]'
rmdir "$BT_LOCK"; tick 1
check "lock free again: connects"               '[ -f "$SIM/connected" ] && [ ! -d "$BT_LOCK" ]'
check "pairs while holding the lock"            'grep -q -- "^--pair aa-bb-cc-dd-ee-ff locked" "$SIM/calls"'
: > "$SIM/calls"; rm "$SIM/kvm"; tick 2
check "holds the lock until the release is done" 'grep -q -- "^--unpair aa-bb-cc-dd-ee-ff locked" "$SIM/calls" && grep -q -- "^--is-connected aa-bb-cc-dd-ee-ff locked" "$SIM/calls"'
check "then lets go of it"                      '[ ! -f "$SIM/connected" ] && [ ! -d "$BT_LOCK" ]'
mkdir "$BT_LOCK"; touch -t 202001010000 "$BT_LOCK"; touch "$SIM/kvm"; tick 1
check "a lock left by a killed tick is ignored" '[ -f "$SIM/connected" ] && [ ! -d "$BT_LOCK" ]'

# Keep-awake: a released trackpad nobody takes is paired again 25 s later, held 3 s and let go, while the KVM is away.
touch "$SIM/kvm"; tick 1; rm "$SIM/kvm"; tick 2; : > "$SIM/calls"; tick 2
check "released: waits 25 s before checking on it" '! grep -q -- "--pair" "$SIM/calls"'
setstate nextawake 1; tick 1
check "nobody took it: pairs, then lets go again" 'grep -q -- "^--pair aa-bb-cc-dd-ee-ff locked" "$SIM/calls" && grep -q -- "^--unpair aa-bb-cc-dd-ee-ff locked" "$SIM/calls" && [ ! -f "$SIM/paired" ] && grep -q "keeping it awake" "$D/log.txt"'
check "and checks again 25 s later"             '[ $(sed -n "s/^nextawake=//p" "$D/state") -ge $(($(date +%s) + 20)) ]'
touch "$SIM/pc-has-it"; setstate nextawake 1; tick 1
check "another computer has it: stops"          'grep -q "another computer has the trackpad" "$D/log.txt" && grep -qx "nextawake=0" "$D/state"'
rm "$SIM/pc-has-it"; touch "$SIM/kvm"; tick 1; rm "$SIM/kvm"; tick 2; setstate nextawake 1; setstate awakeend 1000; : > "$SIM/calls"; tick 1
check "keeps it awake past 10 minutes"          'grep -q -- "^--pair aa-bb-cc-dd-ee-ff locked" "$SIM/calls" && ! grep -q "after 10 minutes" "$D/log.txt"'
touch "$SIM/kvm"; tick 1; rm "$SIM/kvm"; tick 2; touch "$SIM/kvm"; tick 1
check "KVM back: stops keeping it awake"        '[ -f "$SIM/connected" ] && grep -qx "nextawake=0" "$D/state"'
# 2026-12-07 00:25:22: the KVM came back in the middle of a round; the round let go and the trackpad had to be paired again.
rm "$SIM/kvm"; tick 2; touch "$SIM/kvm-during-round"; setstate nextawake 1; : > "$SIM/calls"; tick 1; rm "$SIM/kvm-during-round"
check "KVM back during a round: keeps it"       '[ -f "$SIM/connected" ] && ! grep -q -- "--unpair" "$SIM/calls" && grep -q "came back during the keep-awake round" "$D/log.txt"'
: > "$SIM/calls"; tick 1
check "and needs no new pairing"                '! grep -q -- "--pair" "$SIM/calls" && grep -qx "want=0" "$D/state" && grep -qx "nextawake=0" "$D/state"'

# A trackpad that stopped answering only wakes by hand, so the user is told once per arrival.
rm "$SIM/kvm"; tick 2; rm -f "$SIM/notes"
touch "$SIM/kvm" "$SIM/pc-has-it"; tick 6
check "trackpad not answering: tells the user once" '[ $(wc -l < "$SIM/notes") = 1 ] && grep -q "isn.t answering" "$SIM/notes"'
rm "$SIM/pc-has-it"; tick 1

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
