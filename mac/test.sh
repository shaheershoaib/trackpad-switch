#!/bin/bash
# Tests the switching logic with stand-ins for ioreg and blueutil, in a temporary folder. Changes nothing on this computer.
INSTALL="$(cd "$(dirname "$0")" && pwd)/install-trackpad-switch.sh"
T=$(mktemp -d); export HOME="$T/home"; export SIM="$T/sim"
D="$HOME/Library/Application Support/TrackpadSwitch"; mkdir -p "$D" "$T/bin" "$SIM"
bash "$INSTALL" write-tick "$D/tick.sh"
cat > "$T/bin/ioreg" <<'E'
#!/bin/bash
echo '  | |   "idVendor" = 1452'
[ -f "$SIM/kvm" ] && echo '  | |   "idVendor" = 6121'
[ -f "$SIM/cable" ] && echo '  | |   "idProduct" = 804'
exit 0
E
cat > "$T/bin/blueutil" <<'E'
#!/bin/bash
echo "$*" >> "$SIM/calls"
case "$1" in
  --is-connected) [ -f "$SIM/connected" ] && echo 1 || echo 0 ;;
  --unpair) rm -f "$SIM/connected" "$SIM/paired" ;;
  --pair) [ -f "$SIM/pc-has-it" ] && exit 1; touch "$SIM/paired" ;;
  --connect) [ -f "$SIM/paired" ] && touch "$SIM/connected" || exit 1 ;;
esac
E
chmod +x "$T/bin/"*; export PATH="$T/bin:$PATH"
printf 'TRACKPAD="aa-bb-cc-dd-ee-ff"\nKVM_VENDOR=6121\nBLUEUTIL="%s"\n' "$T/bin/blueutil" > "$D/config"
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
touch "$SIM/kvm"; tick 1; setstate grace 0; rm "$SIM/kvm"; tick 2
touch "$SIM/kvm" "$SIM/cable"; : > "$SIM/calls"; tick 2
check "trackpad on a cable: doesn't pair"       '! grep -q -- "--pair" "$SIM/calls"'

[ $fails = 0 ] || { echo "--- log"; cat "$D/log.txt"; }
echo "$fails failed"
rm -rf "$T"
exit $fails
