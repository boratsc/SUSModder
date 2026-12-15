#!/usr/bin/env python3
"""SUS-64: drive the GUI of test VM 202 from the Proxmox host (no guest agent). Only VM 202. Needs Pillow for shot.

  vm202-gui.py shot out.png            screenshot of the console (qm monitor screendump)
  vm202-gui.py click X Y [clicks=1]    left click at pixel X,Y of a 1280x800 screenshot (0 clicks = just move)
  vm202-gui.py key alt-t               qm sendkey (UAC: alt-t accept, alt-n deny; meta_l-up maximises)
  vm202-gui.py type 'C:\\path\\x.exe'   types text (US layout key mapping)

Mouse is a relative PS/2 device that clamps each event to ~255 px, so click() first slams to 0,0 in 7 steps, then moves in
200 px steps. Disable pointer acceleration in the guest first (SystemParametersInfo SPI_SETMOUSE 0,0,0), otherwise the
position drifts. Verify with a screenshot (the pointer is drawn) before clicking anything irreversible.
"""
import subprocess, sys

HOST = "192.168.1.100"
MAP = {' ': 'spc', '.': 'dot', ',': 'comma', '-': 'minus', '=': 'equal', '/': 'slash', '\\': 'backslash', ';': 'semicolon',
       "'": 'apostrophe', '`': 'grave_accent', '[': 'bracket_left', ']': 'bracket_right', '\n': 'ret', '\t': 'tab'}
SHIFT = {'!': '1', '@': '2', '#': '3', '$': '4', '%': '5', '^': '6', '&': '7', '*': '8', '(': '9', ')': '0', '_': 'minus',
         '+': 'equal', ':': 'semicolon', '"': 'apostrophe', '<': 'comma', '>': 'dot', '?': 'slash', '{': 'bracket_left',
         '}': 'bracket_right', '|': 'backslash', '~': 'grave_accent'}


def ssh(cmd, stdin=None):
    return subprocess.run(["ssh", "-o", "LogLevel=ERROR", HOST, cmd], input=stdin, text=True, capture_output=True)


def monitor(lines):
    ssh("sudo qm monitor 202 >/dev/null 2>&1", "\n".join(lines) + "\n")


def shot(out):
    ssh('echo "screendump /tmp/s202-gui.ppm" | sudo qm monitor 202 >/dev/null 2>&1; sudo chmod 644 /tmp/s202-gui.ppm')
    subprocess.run(["scp", "-q", "-o", "LogLevel=ERROR", f"{HOST}:/tmp/s202-gui.ppm", "/tmp/s202-gui.ppm"], check=True)
    from PIL import Image
    Image.open("/tmp/s202-gui.ppm").save(out)


def click(x, y, n=1):
    cmds = ["mouse_move -250 -250"] * 7
    xs, ys = [], []
    for v, acc in ((x, xs), (y, ys)):
        while v > 0:
            acc.append(min(v, 200)); v -= 200
    for i in range(max(len(xs), len(ys))):
        cmds.append(f"mouse_move {xs[i] if i < len(xs) else 0} {ys[i] if i < len(ys) else 0}")
    cmds += ["mouse_button 1", "mouse_button 0"] * n
    monitor(cmds)


def type_text(text):
    keys = []
    for c in text:
        keys.append(MAP[c] if c in MAP else 'shift-' + SHIFT[c] if c in SHIFT else 'shift-' + c.lower() if c.isupper() else c)
    ssh(" ; ".join(f"sudo qm sendkey 202 {k}" for k in keys))


if __name__ == "__main__":
    a = sys.argv[1:]
    if a[:1] == ["shot"]: shot(a[1])
    elif a[:1] == ["click"]: click(int(a[1]), int(a[2]), int(a[3]) if len(a) > 3 else 1)
    elif a[:1] == ["key"]: ssh(f"sudo qm sendkey 202 {a[1]}")
    elif a[:1] == ["type"]: type_text(a[1])
    else: sys.exit(__doc__)
