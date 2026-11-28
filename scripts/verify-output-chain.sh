#!/usr/bin/env bash
# Verify the router-side fake -> real restoration (nft "type nat hook output" chain) used by
# FakeIpDnsApp. Theory: docs/nft-output-chain.md. Snippets: nft/output-chain.nft and
# nft/output-chain-per-family.nft.
#
# Run this ON THE ROUTER (Linux, root or CAP_NET_ADMIN). Nothing is changed unless --probe is
# given, and --probe always removes what it added.
#
# Usage: sudo scripts/verify-output-chain.sh [options]
#   --table NAME    nft table name (dnsApp.config: ipv4TableName / ipv6TableName; default vpn)
#   --map4 NAME     IPv4 map name (dnsApp.config: ipv4MapName; default fakeip_map)
#   --map6 NAME     IPv6 map name (dnsApp.config: ipv6MapName; default fakeip6_map)
#   --range4 CIDR   fake IPv4 range (default 198.18.0.0/15)
#   --range6 CIDR   fake IPv6 range (default fc00::/110)
#   --test          probe what the app already mapped: ping a fake address, watch the counters
#   --probe         add a temporary fake -> real pair, test it, remove it (for an empty map)
#   --fake ADDR     probe key (IPv4; default: the end of --range4, the least likely to be used)
#   --fake6 ADDR    probe key (IPv6; without it IPv6 is not probed)
#   --real ADDR     probe value (default: first global IPv4 address of this host)
#   --dry-run-nft   run "nft -c -f" on the snippets in nft/ without applying anything
#   -h, --help      show this help
#
# Exit code: 0 - no hard failure, 1 - at least one FAIL, 2 - usage or environment error.

set -u

TABLE=${TABLE:-vpn}
MAP4=${MAP4:-fakeip_map}
MAP6=${MAP6:-fakeip6_map}
RANGE4=${RANGE4:-198.18.0.0/15}
RANGE6=${RANGE6:-fc00::/110}
TEST=0
PROBE=0
DRYRUN=0
PROBE_REAL=${PROBE_REAL:-}
PROBE_FAKE=${PROBE_FAKE:-}
PROBE_FAKE6=${PROBE_FAKE6:-}

FAILED=0
WARNED=0
ADDED=""   # space separated "family|map|key" records added by --probe

pass() { printf '  [ OK ] %s\n' "$1"; }
warn() { printf '  [WARN] %s\n' "$1"; WARNED=$((WARNED + 1)); }
fail() { printf '  [FAIL] %s\n' "$1"; FAILED=$((FAILED + 1)); }
info() { printf '       %s\n' "$1"; }
head_() { printf '\n== %s\n' "$1"; }

usage() { awk 'NR >= 2 { if ($0 !~ /^#/) exit; print }' "$0" | sed 's/^# \{0,1\}//'; }

while [ $# -gt 0 ]; do
    case "$1" in
        --table) TABLE=$2; shift 2 ;;
        --map4) MAP4=$2; shift 2 ;;
        --map6) MAP6=$2; shift 2 ;;
        --range4) RANGE4=$2; shift 2 ;;
        --range6) RANGE6=$2; shift 2 ;;
        --test) TEST=1; shift ;;
        --probe) PROBE=1; TEST=1; shift ;;
        --fake) PROBE_FAKE=$2; shift 2 ;;
        --fake6) PROBE_FAKE6=$2; shift 2 ;;
        --real) PROBE_REAL=$2; shift 2 ;;
        --dry-run-nft) DRYRUN=1; shift ;;
        -h|--help) usage; exit 0 ;;
        *) printf 'unknown option: %s\n\n' "$1" >&2; usage >&2; exit 2 ;;
    esac
done

[ -n "$MAP4" ] || MAP4=fakeip_map
[ -n "$MAP6" ] || MAP6=fakeip6_map

have() { command -v "$1" >/dev/null 2>&1; }

list_tables() { nft --terse list tables 2>/dev/null; }

# family in which the table $TABLE exists ("inet" / "ip" / "ip6"); empty when it does not
table_family() {
    list_tables | awk -v t="$TABLE" '$1 == "table" && $3 == t { print $2; exit }'
}

table_exists() {
    list_tables | awk -v t="$TABLE" -v f="$1" \
        '$1 == "table" && $2 == f && $3 == t { found = 1 } END { exit (found ? 0 : 1) }'
}

map_exists() { nft list map "$1" "$TABLE" "$2" >/dev/null 2>&1; }

# "fake : real" pairs of a map (IPv4 : IPv4 and IPv6 : IPv6)
map_entries() {
    nft list map "$1" "$TABLE" "$2" 2>/dev/null \
        | grep -oE '([0-9]{1,3}\.){3}[0-9]{1,3}[ ]*:[ ]*([0-9]{1,3}\.){3}[0-9]{1,3}|[0-9a-fA-F:]{2,}[ ]*:[ ]*[0-9a-fA-F:]{2,}'
}

# first "fake real" pair of a map; empty when the map is empty
first_pair() {
    map_entries "$1" "$2" | head -1 | awk -F' *: *' 'NF == 2 { print $1 " " $2 }'
}

# name of the first chain of this table that is a nat chain on the output hook
nat_output_chain() {
    nft --terse list table "$1" "$TABLE" 2>/dev/null \
        | awk '/chain[ \t]+[^ \t]+[ \t]*\{/ { name = $2 }
               /type nat hook output/ { if (name != "") { print name; exit } }'
}

chain_counter_sum() {
    nft list chain "$1" "$TABLE" "$2" 2>/dev/null \
        | grep -oE 'counter packets [0-9]+' | awk '{ s += $3 } END { print s + 0 }'
}

# last usable address of an IPv4 CIDR: the app's ring allocator starts at the beginning of the
# range, so the end of it is the least likely to be in use
last_usable_v4() {
    cidr=$1
    base=${cidr%%/*}
    prefix=${cidr##*/}
    last=253
    case "$prefix" in
        ''|*[!0-9]*) : ;;
        *)
            if [ "$prefix" -ge 8 ] && [ "$prefix" -le 30 ]; then
                last=$((2 ** (32 - prefix) - 3))
                [ "$last" -gt 16777213 ] && last=16777213
            fi
            ;;
    esac
    awk -v b="$base" -v l="$last" 'BEGIN {
        split(b, o, ".")
        idx = o[1] * 16777216 + o[2] * 65536 + o[3] * 256 + o[4] + l
        printf "%d.%d.%d.%d\n", int(idx / 16777216), int(idx / 65536) % 256, int(idx / 256) % 256, idx % 256
    }'
}

first_global_v4() {
    ip -4 -o addr show scope global 2>/dev/null | awk '{ split($4, a, "/"); print a[1]; exit }'
}

pick_probe_real() {
    if [ -n "$PROBE_REAL" ]; then printf '%s\n' "$PROBE_REAL"; return; fi
    a=$(first_global_v4)
    if [ -n "$a" ]; then printf '%s\n' "$a"; return; fi
    printf '127.0.0.1\n'
}

ping_probe() {
    proto=$1
    addr=$2
    file=/tmp/fakeipdns_verify_ping.$$
    if [ "$proto" = "6" ]; then
        ping -6 -c 2 -W 2 "$addr" >"$file" 2>&1 || ping6 -c 2 -W 2 "$addr" >"$file" 2>&1
    else
        ping -4 -c 2 -W 2 "$addr" >"$file" 2>&1 || ping -c 2 -W 2 "$addr" >"$file" 2>&1
    fi
    rc=$?
    if [ "$rc" -ne 0 ]; then
        grep -oE 'Network is unreachable|Destination unreachable|100% packet loss|unknown host|invalid' "$file" \
            | head -1 | sed 's/^/       /'
    fi
    rm -f "$file"
    return $rc
}

conntrack_flush_to() {
    if have conntrack; then
        if conntrack -D "$1" >/dev/null 2>&1; then
            info "removed conntrack entries for $1"
        else
            info "no conntrack entry for $1 to remove"
        fi
    else
        info "conntrack tool not installed: an existing flow keeps the translation it got on its first packet"
    fi
}

cleanup_probes() {
    for item in $ADDED; do
        fam=${item%%|*}
        rest=${item#*|}
        map=${rest%%|*}
        key=${rest#*|}
        if nft delete element "$fam" "$TABLE" "$map" "{ $key }" 2>/dev/null; then
            info "removed probe element $fam $TABLE $map { $key }"
        else
            warn "could not remove the probe element - do it by hand: nft delete element $fam $TABLE $map { $key }"
        fi
    done
    ADDED=""
}

# probe one layout: family, map, fake key, real value, protocol
probe_one() {
    fam=$1
    map=$2
    fake=$3
    real=$4
    proto=$5

    if ! table_exists "$fam"; then
        info "no table $fam $TABLE - this layout is not used, nothing probed"
        return
    fi
    if ! map_exists "$fam" "$map"; then
        fail "no map $fam $TABLE $map - the app has nothing to publish mappings to"
        return
    fi

    chain=$(nat_output_chain "$fam")
    if [ -z "$chain" ]; then
        fail "no 'type nat hook output' chain in $fam $TABLE - router-generated traffic keeps its fake destination"
        return
    fi

    err=$(nft add element "$fam" "$TABLE" "$map" "{ $fake : $real }" 2>&1)
    if [ -n "$err" ]; then
        case "$err" in
            *"File exists"*|*"already exists"*)
                warn "probe key $fake is already mapped - testing the entry that is there now"
                real=$(first_pair "$fam" "$map" | cut -d' ' -f2)
                ;;
            *)
                fail "could not add $fake : $real to $fam $TABLE $map: $err"
                return
                ;;
        esac
    else
        ADDED="$ADDED $fam|$map|$fake"
        info "added probe pair: $fake : $real"
    fi

    before=$(chain_counter_sum "$fam" "$chain")
    ip route get "$fake" 2>&1 | head -1 | sed 's/^/       fib before probe: /'
    conntrack_flush_to "$fake"

    if ping_probe "$proto" "$fake"; then
        pass "$fam: ping $fake -> $real succeeded"
    else
        warn "$fam: ping $fake did not complete. Check the route of $real, filter rules and (IPv6) the link-local source note in docs/nft-output-chain.md"
    fi

    after=$(chain_counter_sum "$fam" "$chain")
    info "$fam chain '$chain' counters: $before -> $after (delta $((after - before)))"
    if [ "$after" -gt "$before" ]; then
        pass "$fam: the nat output chain saw the packet"
    else
        fail "$fam: the chain counter did not move - the packet never reached the chain (no route for $fake, wrong table family, or the rule does not match)"
    fi
}

probe_mode() {
    fake4=${PROBE_FAKE:-$(last_usable_v4 "$RANGE4")}
    real4=$(pick_probe_real)

    head_ "probe (temporary map entries, removed afterwards)"
    info "fake key: $fake4, real value: $real4 (override with --fake and --real)"
    trap cleanup_probes EXIT INT TERM

    probe_one inet "$MAP4" "$fake4" "$real4" 4
    probe_one ip "$MAP4" "$fake4" "$real4" 4

    if [ -n "$PROBE_FAKE6" ]; then
        probe_one inet "$MAP6" "$PROBE_FAKE6" "${PROBE_REAL:-::1}" 6
        probe_one ip6 "$MAP6" "$PROBE_FAKE6" "${PROBE_REAL:-::1}" 6
    else
        info "IPv6 not probed: pass --fake6 an address of $RANGE6 (and read the source-address note first)"
    fi
}

test_mode() {
    head_ "test (ping what the app has already mapped)"
    tested=0
    for fam in inet ip ip6; do
        table_exists "$fam" || continue
        map=$MAP4
        proto=4
        if [ "$fam" = "ip6" ]; then map=$MAP6; proto=6; fi

        pair=$(first_pair "$fam" "$map")
        if [ -z "$pair" ]; then
            warn "$fam $TABLE $map has no entries to probe"
            continue
        fi
        fake=${pair%% *}
        real=${pair##* }

        chain=$(nat_output_chain "$fam")
        if [ -z "$chain" ]; then
            fail "$fam $TABLE has mappings but no 'type nat hook output' chain"
            continue
        fi

        before=$(chain_counter_sum "$fam" "$chain")
        conntrack_flush_to "$fake"
        if ping_probe "$proto" "$fake"; then
            pass "$fam: ping $fake reached its destination (map says -> $real)"
        else
            warn "$fam: ping $fake did not complete (route/filter problem, or the chain does not translate)"
        fi
        after=$(chain_counter_sum "$fam" "$chain")
        info "$fam chain '$chain' counters: $before -> $after (delta $((after - before)))"
        if [ "$after" -gt "$before" ]; then
            pass "$fam: the nat output chain saw the packet"
        else
            fail "$fam: the chain counter did not move - the packet never reached the nat output chain"
        fi
        tested=$((tested + 1))
    done
    if [ "$tested" -eq 0 ]; then
        warn "nothing probed: make the DNS server answer a query first (that is what fills the map), or use --probe"
    fi
}

if ! have nft; then
    printf 'nft is not available: run this script on the router (nftables must be in PATH)\n' >&2
    exit 2
fi
if ! have ip; then
    printf 'ip (iproute2) is not available\n' >&2
    exit 2
fi

head_ "environment"
info "kernel: $(uname -r)"
info "$(nft --version 2>&1 | head -1)"
if [ "$(id -u)" != 0 ]; then
    warn "not running as root: reading the ruleset may work, changing it will not"
fi

head_ "tables and their families"
tables=$(list_tables)
if [ -z "$tables" ]; then
    fail "nft reports no tables: the ruleset is empty or this user may not read it"
else
    printf '%s\n' "$tables" | sed 's/^/       /'
fi
fam=$(table_family)
if [ -z "$fam" ]; then
    fail "no table named '$TABLE' in any family: the app has nothing to publish mappings to"
else
    info "table '$TABLE' exists in family: $fam"
    if [ "$fam" = "inet" ]; then
        warn "FakeIpDnsApp writes elements with the families 'ip' and 'ip6' (Services/LocalNftIpMap.cs, GetTarget). Against an inet-only table those commands fail with \"Error: No such file or directory; did you mean table '...' in family inet?\", so no mapping is created. Either create per-family tables (the nft/output-chain-per-family.nft layout) or add the elements as 'nft add element inet $TABLE $MAP4 ...'."
    fi
fi

head_ "maps"
seen=""
# which map belongs to which family: inet holds both, ip only the IPv4 one, ip6 only the IPv6 one
for spec in "inet:$MAP4" "inet:$MAP6" "ip:$MAP4" "ip6:$MAP6"; do
    fam=${spec%%:*}
    map=${spec#*:}
    table_exists "$fam" || continue
    case " $seen " in
        *" $fam/$map "*) continue ;;
    esac
    seen="$seen $fam/$map"
    if ! map_exists "$fam" "$map"; then
        warn "$fam $TABLE $map does not exist (tables and maps are created by the operator; the app only adds elements)"
        continue
    fi
    nft list map "$fam" "$TABLE" "$map" 2>/dev/null | grep -E 'type |flags ' | sed "s/^/       $fam: /"
    entries=$(map_entries "$fam" "$map")
    count=$(printf '%s\n' "$entries" | grep -c .)
    if [ "$count" -gt 0 ]; then
        pass "$fam $TABLE $map: $count entries, first one: $(printf '%s\n' "$entries" | head -1)"
    else
        warn "$fam $TABLE $map is empty (no mapping published yet)"
    fi
done

head_ "chains hooked to the output hook"
nat_chain=0
for fam in inet ip ip6; do
    table_exists "$fam" || continue
    chain=$(nat_output_chain "$fam")
    if [ -n "$chain" ]; then
        nat_chain=1
        pass "$fam $TABLE: chain '$chain' is a nat chain on the output hook"
        nft list chain "$fam" "$TABLE" "$chain" 2>/dev/null | sed 's/^/       /'
    else
        warn "$fam $TABLE has no 'type nat hook output' chain: traffic the router generates itself keeps the fake destination and follows the fake-range route"
    fi
done
if [ "$nat_chain" -eq 0 ]; then
    info "install one of the snippets: nft/output-chain.nft (inet) or nft/output-chain-per-family.nft (ip + ip6)"
fi

head_ "routes of the fake ranges"
for range in "$RANGE4" "$RANGE6"; do
    probe=${range%%/*}
    out=$(ip route get "$probe" 2>&1)
    printf '%s\n' "$out" | head -1 | sed 's/^/       /'
    case "$out" in
        *"blackhole"*|*"unreachable"*|*"prohibit"*|*"Permission denied"*|*"Invalid argument"*)
            fail "$range has no device route: a locally generated packet is destroyed before netfilter, so the nat output chain can never see it. Point the range at an interface: ip route add $range dev <iface>"
            ;;
        *)
            pass "$range is routed to an interface"
            case "$out" in
                *"src fe80:"*)
                    warn "$range makes the kernel pick a link-local source: after the destination is translated the packet usually never comes back. Give the route an explicit source: ip -6 route add $range dev <iface> src <addr>"
                    ;;
            esac
            ;;
    esac
done

if [ "$DRYRUN" -eq 1 ]; then
    head_ "dry run of the snippets (nft -c -f changes nothing)"
    dir=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
    for snippet in "$dir/nft/output-chain.nft" "$dir/nft/output-chain-per-family.nft"; do
        if [ ! -f "$snippet" ]; then
            warn "missing $snippet"
            continue
        fi
        if out=$(nft -c -f "$snippet" 2>&1); then
            pass "$snippet: syntax and map references are fine"
        else
            fail "$snippet:"
            printf '%s\n' "$out" | head -8 | sed 's/^/       /'
        fi
    done
fi

if [ "$PROBE" -eq 1 ]; then
    probe_mode
    cleanup_probes
elif [ "$TEST" -eq 1 ]; then
    test_mode
fi

head_ "summary"
printf '  failures: %s, warnings: %s\n' "$FAILED" "$WARNED"
if [ "$FAILED" -gt 0 ]; then
    printf '  see docs/nft-output-chain.md: the table family section and the list of common mistakes\n'
    exit 1
fi
exit 0
