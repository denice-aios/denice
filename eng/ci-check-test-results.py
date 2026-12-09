"""Fail CI if no test in the requested scope produced a TRX result."""
from pathlib import Path
import sys
from xml.etree import ElementTree


def main(target, scope, directory):
    total = 0
    for report in sorted(Path(directory).rglob("*.trx")):
        root = ElementTree.parse(report).getroot()
        total += sum(1 for element in root.iter() if element.tag.rsplit("}", 1)[-1] == "UnitTestResult")
    if not total:
        raise SystemExit(f"::error::{target}: no test results for {scope!r} in {directory}")
    print(f"{target}: {total} test results for {scope!r}")


if __name__ == "__main__":
    main(*sys.argv[1:])
