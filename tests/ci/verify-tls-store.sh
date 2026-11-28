#!/usr/bin/env bash
# Behaviour checks for the managed TLS certificate store helper.
# Uses only the host openssl, temporary directories and fixture certificates.
set -Eeuo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."

helper="$PWD/deploy/nginx/sealforge-tls.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "FAIL: $*" >&2; exit 1; }

[[ -f "$helper" ]] || fail "missing deploy/nginx/sealforge-tls.sh"
sh -n "$helper" || fail "helper syntax"

host="sealforge.test"
export SEALFORGE_PUBLIC_URL="https://$host"

fingerprint() {
    openssl x509 -in "$1" -outform DER | openssl dgst -sha256 | sed 's/^.*= *//' | tr -d ':' | tr '[:lower:]' '[:upper:]'
}

# --- fixtures --------------------------------------------------------------
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=TLS test CA" \
    -keyout "$work/ca.key" -out "$work/ca.pem" >/dev/null 2>&1

issue() { # issue <name> <san> [eku]
    local name="$1" san="$2" eku="${3:-serverAuth}"
    openssl req -new -newkey rsa:2048 -nodes -subj "/CN=$name" \
        -keyout "$work/$name.key" -out "$work/$name.csr" >/dev/null 2>&1
    printf 'subjectAltName=%s\nextendedKeyUsage=%s\nbasicConstraints=CA:FALSE\nkeyUsage=digitalSignature,keyEncipherment\n' \
        "$san" "$eku" >"$work/$name.ext"
    openssl x509 -req -in "$work/$name.csr" -CA "$work/ca.pem" -CAkey "$work/ca.key" \
        -CAcreateserial -days 30 -sha256 -extfile "$work/$name.ext" \
        -out "$work/$name.pem" >/dev/null 2>&1
}

issue leaf "DNS:$host"

store="$work/store"
run() { SEALFORGE_CERT_DIR="$store" sh "$helper" "$@"; }
active_cert="$store/fullchain.pem"

# --- empty store generates, then keeps, one self-signed identity ----------
out="$(run ensure)" || fail "ensure on an empty store failed"
[[ -f "$active_cert" && -f "$store/key.pem" ]] || fail "ensure did not create the active pair"
[[ -f "$store/state/initialized" ]] || fail "ensure did not mark the store initialized"
[[ "$(stat -c '%a' "$store/key.pem")" == "600" ]] || fail "active key permissions are not 600"
first="$(fingerprint "$active_cert")"
run ensure >/dev/null || fail "second ensure failed"
[[ "$(fingerprint "$active_cert")" == "$first" ]] || fail "restart regenerated the certificate"
[[ "$(run mode)" == "self-signed" ]] || fail "generated certificate is not reported self-signed"
openssl x509 -in "$active_cert" -noout -ext subjectAltName | grep -Fq "DNS:$host" \
    || fail "generated certificate SAN does not match the public URL"
grep -Fq "replace it" <<<"$out" || fail "generation did not warn about replacing the certificate"

# --- a damaged pair fails closed instead of regenerating ------------------
cp "$store/key.pem" "$work/previous-key.pem"
cp "$work/leaf.key" "$store/key.pem"
if run ensure >/dev/null 2>&1; then fail "ensure accepted a mismatched pair"; fi
[[ "$(fingerprint "$active_cert")" == "$first" ]] || fail "failed validation replaced the certificate"
cp "$work/previous-key.pem" "$store/key.pem"

# --- a removed pair in an initialized store is fatal ----------------------
rm -f "$store/fullchain.pem"
if run ensure >/dev/null 2>&1; then fail "ensure regenerated a missing pair in an initialized store"; fi

# --- import: valid CA pair, wrong key, wrong SAN, broken chain ------------
store2="$work/store2"
# Seed the store so import has an active pair to replace.
SEALFORGE_CERT_DIR="$store2" sh "$helper" ensure >/dev/null
run2() { SEALFORGE_CERT_DIR="$store2" sh "$helper" "$@"; }
seed="$(fingerprint "$store2/fullchain.pem")"

run2 import --cert "$work/leaf.pem" --key "$work/leaf.key" >/dev/null \
    || fail "valid CA pair import failed"
[[ "$(fingerprint "$store2/fullchain.pem")" == "$(fingerprint "$work/leaf.pem")" ]] \
    || fail "import did not activate the supplied certificate"
[[ "$(run2 mode)" == "ca-issued" ]] || fail "imported CA certificate is reported self-signed"

run2 import --cert "$work/leaf.pem" --key "$work/ca.key" >/dev/null 2>&1 \
    && fail "import accepted a mismatched key"
run2 import --cert "$work/leaf.pem" --key "$work/leaf.key" >/dev/null 2>&1 \
    || true
[[ "$(fingerprint "$store2/fullchain.pem")" == "$(fingerprint "$work/leaf.pem")" ]] \
    || fail "rejected import changed the active certificate"

issue wrong-san "DNS:other.test"
run2 import --cert "$work/wrong-san.pem" --key "$work/wrong-san.key" >/dev/null 2>&1 \
    && fail "import accepted a certificate with the wrong SAN"
run2 import --cert "$work/leaf.pem" --key "$work/leaf.key" >/dev/null 2>&1 || true

cat "$work/leaf.pem" "$work/wrong-san.pem" >"$work/broken-chain.pem"
run2 import --cert "$work/broken-chain.pem" --key "$work/leaf.key" >/dev/null 2>&1 \
    && fail "import accepted an unordered certificate chain"
run2 import --cert "$work/leaf.pem" --key "$work/leaf.key" >/dev/null 2>&1 || true

issue no-eku "DNS:$host" clientAuth
run2 import --cert "$work/no-eku.pem" --key "$work/no-eku.key" >/dev/null 2>&1 \
    && fail "import accepted a certificate without serverAuth usage"
run2 import --cert "$work/leaf.pem" --key "$work/leaf.key" >/dev/null 2>&1 || true

run2 import --cert "$work/leaf.pem" --key "$work/leaf.key" --ca "$work/ca.pem" >/dev/null \
    || fail "import with the issuing CA failed"
[[ "$(fingerprint "$store2/fullchain.pem")" == "$(fingerprint "$work/leaf.pem")" ]] \
    || fail "import with CA changed the active certificate"

# --- CSR round trip and rollback -----------------------------------------
before_csr="$(fingerprint "$store2/fullchain.pem")"
csr="$(run2 csr)" || fail "CSR generation failed"
grep -q "BEGIN CERTIFICATE REQUEST" <<<"$csr" || fail "csr did not print a request"
[[ -f "$store2/pending/key.pem" && -f "$store2/pending/request.csr" ]] || fail "pending CSR files missing"
[[ "$(stat -c '%a' "$store2/pending/key.pem")" == "600" ]] || fail "pending key permissions are not 600"
second_csr="$(run2 csr)"
[[ "$second_csr" != "$csr" ]] || fail "a second CSR did not replace the pending request"
openssl req -in "$store2/pending/request.csr" -noout -text | grep -Fq "DNS:$host" \
    || fail "CSR does not request the public host SAN"

openssl x509 -req -in "$store2/pending/request.csr" -CA "$work/ca.pem" -CAkey "$work/ca.key" \
    -CAcreateserial -days 30 -sha256 -extfile "$work/leaf.ext" -out "$work/response.pem" >/dev/null 2>&1
run2 install-response --cert "$work/response.pem" >/dev/null || fail "install-response failed"
[[ "$(fingerprint "$store2/fullchain.pem")" == "$(fingerprint "$work/response.pem")" ]] \
    || fail "install-response did not activate the signed certificate"
[[ ! -e "$store2/pending/key.pem" && ! -e "$store2/pending/request.csr" ]] \
    || fail "install-response kept the pending key"

run2 rollback >/dev/null || fail "rollback failed"
[[ "$(fingerprint "$store2/fullchain.pem")" == "$before_csr" ]] \
    || fail "rollback did not restore the previous certificate"
run2 rollback >/dev/null 2>&1 && fail "rollback succeeded without a previous pair"

# --- IP public URL generates and validates an IP SAN ---------------------
store3="$work/store3"
SEALFORGE_CERT_DIR="$store3" SEALFORGE_PUBLIC_URL="https://10.20.30.40" sh "$helper" ensure >/dev/null \
    || fail "IP public URL generation failed"
openssl x509 -in "$store3/fullchain.pem" -noout -ext subjectAltName | grep -Fq "IP Address:10.20.30.40" \
    || fail "generated IP certificate lacks the IP SAN"
SEALFORGE_CERT_DIR="$store3" SEALFORGE_PUBLIC_URL="https://10.20.30.41" sh "$helper" ensure >/dev/null 2>&1 \
    && fail "ensure accepted a certificate for a different IP"

# --- an unparsable notBefore must fail closed, not pass silently ----------
store4="$work/store4"
SEALFORGE_CERT_DIR="$store4" sh "$helper" ensure >/dev/null
mkdir -p "$work/nodate"
cat >"$work/nodate/date" <<'DATE'
#!/bin/sh
# Simulates a date implementation without certificate-date parsing while
# still answering "now", so only the notBefore check is affected.
[ "$1" = "-d" ] && exit 1
exec /bin/date "$@"
DATE
chmod +x "$work/nodate/date"
if SEALFORGE_CERT_DIR="$store4" PATH="$work/nodate:$PATH" sh "$helper" ensure >/dev/null 2>&1; then
    fail "an unparsable notBefore passed validation"
fi
SEALFORGE_CERT_DIR="$store4" sh "$helper" ensure >/dev/null \
    || fail "the store was damaged by the failed date check"

echo "TLS certificate store: PASS"
