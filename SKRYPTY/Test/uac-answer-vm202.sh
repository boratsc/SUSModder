#!/usr/bin/env bash
# SUS-64: answers UAC consent prompts on test VM 202 from the Proxmox host (the secure desktop is invisible to the guest).
# Polls the VM screen (qm monitor screendump), recognises the consent dialog by pixel colours (Polish Windows 11, 1280x800),
# saves a screenshot of every prompt and presses alt-t (accept) or alt-n (deny). Only touches VM 202.
#
# Usage: uac-answer-vm202.sh accept|deny [max_prompts=10] [idle_seconds=90] [out_dir=/tmp/uac-vm202]
set -euo pipefail
mode="${1:?accept|deny}"; max="${2:-10}"; idle="${3:-90}"; out="${4:-/tmp/uac-vm202}"
case "$mode" in accept) key=alt-t;; deny) key=alt-n;; *) echo "mode: accept|deny" >&2; exit 2;; esac
host="${PVE_HOST:-192.168.1.100}"; mkdir -p "$out"
answered=0; last=$(date +%s)
while (( answered < max )) && (( $(date +%s) - last < idle )); do
  ssh -o LogLevel=ERROR "$host" 'echo "screendump /tmp/s202-uac.ppm" | sudo qm monitor 202 >/dev/null 2>&1; sudo chmod 644 /tmp/s202-uac.ppm' >/dev/null
  scp -q -o LogLevel=ERROR "$host:/tmp/s202-uac.ppm" "$out/cur.ppm"
  if python3 - "$out/cur.ppm" <<'PY'
import sys
from PIL import Image
im = Image.open(sys.argv[1]).convert("RGB")
near = lambda p, c, t=12: all(abs(a - b) <= t for a, b in zip(im.getpixel(p), c))
# consent dialog: grey header, white body, blue default button
sys.exit(0 if near((640, 230), (231, 231, 231)) and near((500, 365), (255, 255, 255)) and near((745, 547), (0, 103, 192)) else 1)
PY
  then
    answered=$((answered + 1)); last=$(date +%s)
    cp "$out/cur.ppm" "$out/prompt-$answered.ppm"
    python3 -c "from PIL import Image; Image.open('$out/prompt-$answered.ppm').save('$out/prompt-$answered.png')"
    ssh -o LogLevel=ERROR "$host" "sudo qm sendkey 202 $key"
    echo "[uac] prompt $answered: $mode ($key), screenshot $out/prompt-$answered.png"
    sleep 3
  else
    sleep 1
  fi
done
echo "[uac] done, answered $answered prompt(s)"
