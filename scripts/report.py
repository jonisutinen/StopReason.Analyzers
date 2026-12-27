"""Prints SRA findings from the compiler's SARIF logs. Fails when a log does not prove that the analyzers ran."""
import json
import pathlib
import sys
import urllib.parse

repo, sarif_dir, project = sys.argv[1:4]
logs = sorted(pathlib.Path(sarif_dir).glob(f"{project}.*.sarif"))
if not logs:
    sys.exit(f"{project}: no compiler log, nothing was analysed")

for log in logs:
    run = json.loads(log.read_text(encoding="utf-8-sig"))["runs"][0]
    # "No findings" and "the analyzer never loaded" look the same in the build output. The rule list tells them apart.
    loaded = {rule["id"] for rule in run["tool"]["driver"].get("rules", [])}
    missing = {"SRA001", "SRA002", "SRA003"} - loaded
    if missing:
        sys.exit(f"{project}: analyzers did not run, missing {', '.join(sorted(missing))}")

    found = [r for r in run.get("results", []) if r["ruleId"].startswith("SRA")]
    print(f"{pathlib.Path(repo).name}/{project}: {len(found)} finding(s)")
    for result in found:
        place = result["locations"][0]["physicalLocation"]
        path = urllib.parse.unquote(urllib.parse.urlparse(place["artifactLocation"]["uri"]).path)
        suppressed = " [suppressed]" if result.get("suppressions") else ""
        print(f"  {result['ruleId']} {path.removeprefix(repo + '/')}:{place['region']['startLine']}{suppressed}")
