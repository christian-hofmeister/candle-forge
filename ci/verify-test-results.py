"""Fail CI when a filtered test run is empty, skipped, or unsuccessful."""

import sys
import xml.etree.ElementTree as ET

namespace = {"trx": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
root = ET.parse(sys.argv[1]).getroot()
results = root.findall("./trx:Results/trx:UnitTestResult", namespace)
if not results or any(result.get("outcome") != "Passed" for result in results):
    sys.exit("Every selected test must execute and pass; empty or skipped runs fail CI.")
print(f"Verified {len(results)} executed, passing tests.")
