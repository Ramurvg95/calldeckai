#!/usr/bin/env bash
# Checks that Vapi fixtures contain no real personal information or secrets (task 6.4). Run in WSL from the
# repository root after scripts/vapi-fixtures/sanitize.ts, and before committing any fixture:
#
#   scripts/vapi-fixtures/check-pii.sh [fixture folder]      # default: tests/DispatchAi.IntegrationTests/Fixtures/vapi
#
# Prints only the file and the kind of each finding, never the value, and exits 1 if there is any. Allowed values:
# the business's own Vapi number and its id (both already public in seed/demo-tenant.json), fictional 555-01xx
# numbers, the sanitizer's placeholder ids, URLs and documentation IP addresses (192.0.2.x).
set -euo pipefail

dir="${1:-tests/DispatchAi.IntegrationTests/Fixtures/vapi}"
[[ -d "$dir" ]] || { echo "No fixture folder: $dir" >&2; exit 2; }

business_number='14016846065'
business_number_id='bafddeb0-34b2-4521-b1cc-e4f35b91a8ac'
findings=0

# Reports each file where the pattern finds a match that the allow pattern does not cover.
check() {
  local kind="$1" pattern="$2" allow="$3" file
  while IFS= read -r -d '' file; do
    if grep -oE -- "$pattern" "$file" | grep -vqE -- "$allow"; then
      echo "FOUND $kind in $file"
      findings=$((findings + 1))
    fi
  done < <(find "$dir" -type f -name '*.json' -print0)
}

check 'phone number (E.164)' '\+[0-9]{8,15}' "^\+($business_number|1555555010[0-9]|155555501[1-9][0-9])$"
check 'phone number (bare digits)' '(^|[^0-9.])1?[0-9]{10}([^0-9]|$)' "(^|[^0-9.])1?(${business_number:1}|55555501[0-9]{2})([^0-9]|$)"
check 'URL' '(https?|wss?)://[^"[:space:]]+' '^https://(example-tunnel\.trycloudflare\.com|redacted\.example\.invalid)(/|$)'
check 'uuid' '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}' "^($business_number_id|00000000-0000-4000-8000-[0-9]{12})$"
check 'IP address' '(^|[^0-9.])([0-9]{1,3}\.){3}[0-9]{1,3}([^0-9.]|$)' '192\.0\.2\.[0-9]{1,3}'
check 'email address' '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}' '@(example\.invalid|example\.com)$'
check 'raw SIP' '(INVITE sip:|p-asserted-identity|"sbcCallSid": "[^"]*[0-9])' '^$'

# Every configured User Secret of the API project (for example Vapi:WebhookSecret), read without ever printing it.
secrets="$(mktemp)"
trap 'rm -f "$secrets"' EXIT
if command -v dotnet > /dev/null; then
  dotnet user-secrets list --project src/DispatchAi.Api 2> /dev/null | sed -n 's/^[^=]* = //p' | awk 'length($0) >= 8' > "$secrets" || true
fi
if [[ -s "$secrets" ]]; then
  while IFS= read -r file; do
    echo "FOUND configured secret value in $file"
    findings=$((findings + 1))
  done < <(grep -rlF -f "$secrets" --include='*.json' "$dir" || true)
else
  echo "Note: no User Secrets found; secret values were not checked." >&2
fi

if ((findings > 0)); then
  echo "$findings finding(s). Do not commit these fixtures." >&2
  exit 1
fi
echo "No personal information or secrets found in $(find "$dir" -type f -name '*.json' | wc -l) fixture file(s) in $dir."
