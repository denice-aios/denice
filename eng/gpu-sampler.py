# Stall-trace experiment: samples each GPU client's accumulated GPU time from the IO registry until killed, and prints,
# per sample, every process whose GPU time grew by at least 5 ms since the previous sample, with the wall clock in ms
# and the device utilization when the driver reports it.
import re
import subprocess
import sys
import time

last = {}
while True:
    now = int(time.time() * 1000)
    text = subprocess.run(["ioreg", "-r", "-c", "IOAccelerator", "-l", "-w0"], capture_output=True, text=True).stdout
    sums = {}
    for node in text.split("+-o ")[1:]:
        gpu = re.search(r'"accumulatedGPUTime" = (\d+)', node)
        creator = re.search(r'"IOUserClientCreator" = "([^"]*)"', node)
        if gpu and creator:
            sums[creator.group(1)] = sums.get(creator.group(1), 0) + int(gpu.group(1))
    util = re.search(r'"Device Utilization %"=(\d+)', text)
    parts = []
    for name, value in sums.items():
        delta = (value - last.get(name, value)) / 1e6
        last[name] = value
        if delta >= 5:
            parts.append(f"{name.replace(' ', '')}={delta:.0f}ms")
    if parts or (util and int(util.group(1)) >= 20):
        print(f"gpu-sample {now} util={util.group(1) if util else '?'}% " + " ".join(parts), flush=True)
