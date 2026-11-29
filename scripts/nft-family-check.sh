#!/bin/bash
# Diagnostic for the nft layout FakeIpDnsApp expects. Read-only: `nft list` + dry-run `nft -c`,
# no rule is ever applied (`nft -c` only checks the script it is given).
#
# Run it on the DNS server host (table and map names default to the shipped dnsApp.config):
#     sudo bash scripts/nft-family-check.sh vpn fakeip_map fakeip6_map
#
# How to read the output:
#   "ip OK" + "ip6 OK" + "inet FAIL"   => per-family tables (table ip vpn + table ip6 vpn):
#                                         exactly what Services/LocalNftIpMap.cs writes to.
#   "inet OK" + "ip FAIL" + "ip6 FAIL" => one table in inet: no version of this app can write into it.
#   "no table named vpn" / "absent"    => tables or maps were never created: create them first.
#
# The trap this script is here to catch: running an `ip`/`ip6` command against an `inet` table (or the
# other way round) fails, but a script fed to `nft --file -` can still exit 0 while printing the error.
# The app decides success by exit code only (NftRunner), so such a run looks like a created mapping with
# an empty map left behind. Non-empty stderr is therefore treated as a failure here too.

TABLE="${1:-vpn}"
MAP4="${2:-fakeip_map}"
MAP6="${3:-fakeip6_map}"

echo "== tables named $TABLE"
nft --terse list tables | grep -w "$TABLE" || echo "no table named $TABLE"

echo "== which family holds it"
for f in inet ip ip6; do
    printf '%-5s ' "$f"
    if nft --terse list table "$f" "$TABLE" >/dev/null 2>&1; then
        echo "table $f $TABLE: EXISTS"
    else
        echo "table $f $TABLE: absent"
    fi
done

echo "== maps"
for f in inet ip ip6; do
    for m in "$MAP4" "$MAP6"; do
        printf '%-5s %-12s ' "$f" "$m"
        line=$(nft --terse list map "$f" "$TABLE" "$m" 2>/dev/null | tr '\n' ' ' | sed 's/  */ /g')
        [ -n "$line" ] && echo "$line" || echo "absent"
    done
done

echo "== app command text checked against these tables (nft -c = dry run, nothing is applied)"
check() {
    err=$(printf '%s\n' "$1" | nft -c --file - 2>&1 >/dev/null)
    code=$?
    if [ $code -eq 0 ] && [ -z "$err" ]; then
        echo "OK   $1"
    else
        echo "FAIL $1 (exit $code)"
        printf '%s\n' "$err" | sed -n '1,2p' | sed 's/^/     /'
    fi
}
check "add element ip  $TABLE $MAP4 { 198.18.0.1 : 10.0.0.1 }"
check "add element ip6 $TABLE $MAP6 { fc00::1 : 2001:db8::1 }"
check "add element inet $TABLE $MAP4 { 198.18.0.1 : 10.0.0.1 }"
check "add element inet $TABLE $MAP6 { fc00::1 : 2001:db8::1 }"
echo "== conclusion"
echo "  'ip/ip6 OK + inet FAIL'  => per-family tables: matches what LocalNftIpMap.cs sends"
echo "  'inet OK + ip/ip6 FAIL'  => inet table: no app version in this repo can write into it"
echo "  'no table named ...'     => operator has not created the tables/maps yet"
