#!/usr/bin/env bash
# Builds every project under a directory that uses the Anthropic package, directly or through another project, with the analyzers attached from
# the outside, and prints the findings. Nothing in the scanned repository changes apart from bin/ and obj/.
#   scripts/scan.sh <repo> [<repo> ...]
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
artifacts="$here/../artifacts/analyzers"
dotnet publish "$here/../src/StopReason.Analyzers.CodeFixes" -c Release -o "$artifacts" --nologo -v q >/dev/null

failed=0
for repo in "$@"; do
  repo="$(cd "$repo" && pwd)"
  sarif="$(mktemp -d)"
  # The restored dependency graph, not the text of the .csproj: test projects get the SDK through a project reference.
  projects=""
  while IFS= read -r project; do
    if ! dotnet restore "$project" --nologo -v q >"$sarif/restore.log" 2>&1; then
      echo "$(basename "$repo"): RESTORE FAILED for $(basename "$project")"; tail -3 "$sarif/restore.log"; failed=1; continue
    fi
    if grep -q '"Anthropic/' "$(dirname "$project")/obj/project.assets.json" 2>/dev/null; then projects+="$project"$'\n'; fi
  done < <(find "$repo" -name '*.csproj' -not -path '*/node_modules/*' -not -path '*/bin/*' | sort)
  if [ -z "$projects" ]; then echo "$(basename "$repo"): no project uses Anthropic"; continue; fi

  while IFS= read -r project; do
    if ! CustomAfterMicrosoftCommonTargets="$here/attach.targets" StopReasonSarifDir="$sarif" \
        dotnet build "$project" --no-incremental --nologo -v q >"$sarif/build.log" 2>&1; then
      echo "$(basename "$repo"): BUILD FAILED"; grep -E 'error' "$sarif/build.log" | sort -u | head -5; failed=1; continue
    fi
    python3 -I "$here/report.py" "$repo" "$sarif" "$(basename "$project" .csproj)" || failed=1
  done <<<"${projects%$'\n'}"
done
exit "$failed"
