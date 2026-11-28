#!/bin/sh
# SealForge managed TLS certificate store.
#
# The store is the single source of truth for the HTTPS certificate and key:
#   <dir>/fullchain.pem      active certificate chain (leaf first)
#   <dir>/key.pem            active private key (mode 600)
#   <dir>/state/initialized  proves the store was provisioned exactly once
#   <dir>/pending/           one pending CSR and its key (never the active pair)
#   <dir>/previous/          one previous active pair for rollback
#
# Commands:
#   ensure                  initialise/import/generate the active pair and validate it
#   status                  human-readable state of the store
#   fingerprint             SHA-256 fingerprint of the active certificate (hex)
#   mode                    self-signed | ca-issued (derived, not configured)
#   import --cert F --key F [--ca F]
#   csr                     create one pending key + CSR (prints the CSR)
#   install-response --cert F [--ca F]
#   rollback                restore the previous active pair
#
# Never generate a replacement for an existing, damaged or expired pair: the
# operator must supply a certificate from the TUI TLS menu instead.
set -eu

CERT_DIR="${SEALFORGE_CERT_DIR:-/var/lib/sealforge/nginx-certs}"
LEGACY_DIR="${SEALFORGE_LEGACY_CERT_DIR:-/etc/nginx/certs}"
PUBLIC_URL="${SEALFORGE_PUBLIC_URL:-https://sealforge.example.com}"

ACTIVE_CERT="$CERT_DIR/fullchain.pem"
ACTIVE_KEY="$CERT_DIR/key.pem"
STATE_FILE="$CERT_DIR/state/initialized"
PREVIOUS_DIR="$CERT_DIR/previous"
PENDING_DIR="$CERT_DIR/pending"

die() { echo "FATAL: $*" >&2; exit 1; }

public_host() {
    host="$PUBLIC_URL"
    host=${host#*://}
    case "$host" in
        \[*\]*) host=${host#\[}; host=${host%%\]*} ;;
        *) host=${host%%/*}; host=${host%%:*} ;;
    esac
    [ -n "$host" ] || die "SEALFORGE_PUBLIC_URL does not contain a host"
    printf '%s' "$host"
}

host() { public_host; }

is_ip_host() {
    case "$1" in
        *:* ) return 0 ;;
        *[!0-9.]* ) return 1 ;;
    esac
    [ "$(printf '%s\n' "$1" | tr '.' '\n' | grep -c .)" -eq 4 ]
}

san_entry() {
    if is_ip_host "$1"; then printf 'IP:%s' "$1"; else printf 'DNS:%s' "$1"; fi
}

fingerprint_of() {
    openssl x509 -in "$1" -outform DER 2>/dev/null \
        | openssl dgst -sha256 2>/dev/null \
        | sed 's/^.*= *//' | tr -d ':' | tr '[:lower:]' '[:upper:]'
}

is_self_signed() {
    issuer=$(openssl x509 -in "$1" -noout -issuer 2>/dev/null | sed 's/^issuer= *//')
    subject=$(openssl x509 -in "$1" -noout -subject 2>/dev/null | sed 's/^subject= *//')
    [ -n "$issuer" ] && [ "$issuer" = "$subject" ]
}

# Exact SAN matching: DNS names, single-label wildcards and IP addresses.
san_matches_host() {
    cert="$1"; expected="$2"
    san_raw=$(openssl x509 -in "$cert" -noout -ext subjectAltName 2>/dev/null || true)
    san_list=$(printf '%s\n' "$san_raw" | tail -n +2 | tr ',' '\n' \
        | sed 's/^ *//;s/ *$//' | tr '[:upper:]' '[:lower:]' | grep -v '^[[:space:]]*$' || true)
    expected_lower=$(printf '%s' "$expected" | tr '[:upper:]' '[:lower:]')
    [ -n "$san_list" ] || die "certificate has no subjectAltName entries"
    if is_ip_host "$expected"; then
        while IFS= read -r entry; do
            case "$entry" in
                "dns:$expected_lower"|"ip address:$expected_lower"|"ipaddress:$expected_lower"|"ip:$expected_lower")
                    return 0 ;;
            esac
        done <<EOF
$san_list
EOF
        return 1
    fi
    while IFS= read -r entry; do
        case "$entry" in
            "dns:$expected_lower")
                return 0 ;;
            "dns:*."*)
                wc_domain=${entry#dns:\*.}
                case "$expected_lower" in
                    *."$wc_domain")
                        prefix=${expected_lower%.$wc_domain}
                        if [ -n "$prefix" ] && [ "${prefix#*.}" = "$prefix" ]; then
                            return 0
                        fi
                        ;;
                esac
                ;;
        esac
    done <<EOF
$san_list
EOF
    return 1
}

# Chain files must be ordered leaf first and each issuer must sign the next.
validate_chain_order() {
    cert="$1"
    pairs=$(openssl crl2pkcs7 -nocrl -certfile "$cert" 2>/dev/null \
        | openssl pkcs7 -print_certs -noout 2>/dev/null \
        | awk '/^subject=/{sub(/^subject= */,""); s=$0; next} /^issuer=/{sub(/^issuer= */,""); printf "%s\t%s\n", s, $0}' || true)
    [ -n "$pairs" ] || die "certificate file does not contain a parseable certificate chain"
    leaf_subject=$(openssl x509 -in "$cert" -noout -subject 2>/dev/null | sed 's/^subject= *//')
    first=1
    previous_issuer=""
    while IFS="$(printf '\t')" read -r subject issuer; do
        if [ "$first" -eq 1 ]; then
            [ "$subject" = "$leaf_subject" ] \
                || die "certificate chain must start with the server certificate"
            first=0
        else
            [ "$previous_issuer" = "$subject" ] \
                || die "certificate chain is not ordered leaf first or is missing an intermediate"
        fi
        previous_issuer="$issuer"
    done <<EOF
$pairs
EOF
}

validate_pair() {
    cert="$1"; key="$2"; label="${3:-certificate}"
    [ -f "$cert" ] || die "$label file not found: $cert"
    [ -f "$key" ] || die "$label private key not found: $key"
    [ -r "$cert" ] && [ -r "$key" ] || die "$label files are not readable"
    openssl x509 -in "$cert" -noout 2>/dev/null || die "$label cannot be parsed as X.509: $cert"
    openssl pkey -in "$key" -noout 2>/dev/null \
        || die "$label private key cannot be parsed (not a supported private key): $key"

    cert_hash=$(openssl x509 -in "$cert" -pubkey -noout 2>/dev/null \
        | openssl pkey -pubin -outform DER 2>/dev/null | openssl dgst -sha256)
    key_hash=$(openssl pkey -in "$key" -pubout -outform DER 2>/dev/null | openssl dgst -sha256)
    [ "$cert_hash" = "$key_hash" ] || die "$label and private key do not match"

    openssl x509 -in "$cert" -checkend 0 >/dev/null 2>&1 || die "$label has expired"
    not_before=$(openssl x509 -in "$cert" -noout -startdate | sed 's/notBefore=//')
    # A date implementation that cannot parse the certificate must not turn the
    # notBefore check into a silent pass (busybox `date` on some base images).
    not_before_epoch=$(date -d "$not_before" +%s 2>/dev/null) \
        || die "$label notBefore cannot be parsed: $not_before"
    [ "$(date +%s)" -ge "$not_before_epoch" ] || die "$label is not yet valid"

    if ! san_matches_host "$cert" "$(host)"; then
        die "$label subjectAltName does not match the public URL host '$(host)'"
    fi

    eku=$(openssl x509 -in "$cert" -noout -ext extendedKeyUsage 2>/dev/null || true)
    case "$eku" in
        "") : ;;
        *"TLS Web Server Authentication"*|*serverAuth*) : ;;
        *) die "$label extendedKeyUsage does not allow TLS server authentication" ;;
    esac

    validate_chain_order "$cert"
}

verify_against_ca() {
    cert="$1"; ca="$2"
    [ -f "$ca" ] || die "CA file not found: $ca"
    tmp_leaf=$(mktemp "${TMPDIR:-/tmp}/sealforge-leaf.XXXXXX")
    openssl x509 -in "$cert" -out "$tmp_leaf" 2>/dev/null || { rm -f "$tmp_leaf"; die "cannot extract the server certificate"; }
    if ! openssl verify -CAfile "$ca" -untrusted "$cert" "$tmp_leaf" >/dev/null 2>&1; then
        rm -f "$tmp_leaf"
        die "certificate does not verify against the supplied CA"
    fi
    rm -f "$tmp_leaf"
}

lock_store() {
    mkdir -p "$CERT_DIR"
    chmod 700 "$CERT_DIR" 2>/dev/null || true
    if command -v flock >/dev/null 2>&1; then
        exec 9>"$CERT_DIR/.lock"
        flock -n 9 || die "another TLS certificate operation is in progress"
    fi
}

backup_active() {
    [ -f "$ACTIVE_CERT" ] && [ -f "$ACTIVE_KEY" ] || return 0
    mkdir -p "$PREVIOUS_DIR"
    chmod 700 "$PREVIOUS_DIR"
    cp "$ACTIVE_CERT" "$PREVIOUS_DIR/fullchain.pem"
    cp "$ACTIVE_KEY" "$PREVIOUS_DIR/key.pem"
    chmod 644 "$PREVIOUS_DIR/fullchain.pem"
    chmod 600 "$PREVIOUS_DIR/key.pem"
}

# Two renames are not one transaction. A crash between them leaves a mismatched
# pair, which the next start rejects with a clear error instead of regenerating.
install_active() {
    cert="$1"; key="$2"; keep_previous="${3:-true}"
    mkdir -p "$CERT_DIR/state"
    chmod 700 "$CERT_DIR"
    if [ "$keep_previous" = "true" ]; then backup_active; fi
    cp "$cert" "$CERT_DIR/.fullchain.pem.new"
    cp "$key" "$CERT_DIR/.key.pem.new"
    chmod 644 "$CERT_DIR/.fullchain.pem.new"
    chmod 600 "$CERT_DIR/.key.pem.new"
    mv -f "$CERT_DIR/.fullchain.pem.new" "$ACTIVE_CERT"
    mv -f "$CERT_DIR/.key.pem.new" "$ACTIVE_KEY"
    : >"$STATE_FILE"
    chmod 644 "$STATE_FILE"
}

generate_self_signed() {
    target_host=$(host)
    entry=$(san_entry "$target_host")
    mkdir -p "$CERT_DIR/state"
    chmod 700 "$CERT_DIR/state"
    chmod 700 "$CERT_DIR"
    tmp_key="$CERT_DIR/.key.pem.new"
    tmp_cert="$CERT_DIR/.fullchain.pem.new"
    echo "Generating a self-signed TLS certificate for $target_host ..."
    openssl req -x509 -newkey rsa:4096 -sha256 -nodes -days 365 \
        -keyout "$tmp_key" -out "$tmp_cert" \
        -subj "/CN=$target_host" \
        -addext "subjectAltName=$entry" \
        -addext "basicConstraints=critical,CA:FALSE" \
        -addext "keyUsage=critical,digitalSignature,keyEncipherment" \
        -addext "extendedKeyUsage=serverAuth" >/dev/null 2>&1 \
        || die "self-signed certificate generation failed"
    chmod 600 "$tmp_key"
    chmod 644 "$tmp_cert"
    validate_pair "$tmp_cert" "$tmp_key" "generated self-signed certificate"
    mv -f "$tmp_cert" "$ACTIVE_CERT"
    mv -f "$tmp_key" "$ACTIVE_KEY"
    : >"$STATE_FILE"
    chmod 644 "$STATE_FILE"
    echo "Self-signed TLS certificate active. Clients do not trust it by default;"
    echo "replace it from the TUI 'TLS certificate' menu when a CA-issued"
    echo "certificate is available."
    echo "SHA-256 fingerprint: $(fingerprint_of "$ACTIVE_CERT")"
}

cmd="${1:-}"; shift || true
case "$cmd" in
    host)
        host
        ;;
    ensure)
        lock_store
        if [ -f "$ACTIVE_CERT" ] || [ -f "$ACTIVE_KEY" ]; then
            validate_pair "$ACTIVE_CERT" "$ACTIVE_KEY" "active TLS certificate"
            echo "Using stored TLS certificate: $ACTIVE_CERT"
            exit 0
        fi
        if [ -f "$STATE_FILE" ]; then
            die "certificate store was initialized but the active pair is missing; supply a certificate from the TUI 'TLS certificate' menu"
        fi
        legacy_cert="${SEALFORGE_TLS_CERT_FILE:-$LEGACY_DIR/fullchain.pem}"
        legacy_key="${SEALFORGE_TLS_KEY_FILE:-$LEGACY_DIR/key.pem}"
        if [ -e "$legacy_cert" ] || [ -e "$legacy_key" ]; then
            [ -f "$legacy_cert" ] && [ -f "$legacy_key" ] \
                || die "legacy certificate input is incomplete ($legacy_cert / $legacy_key)"
            validate_pair "$legacy_cert" "$legacy_key" "legacy TLS certificate"
            install_active "$legacy_cert" "$legacy_key" false
            echo "Imported the existing TLS certificate into the managed store."
            exit 0
        fi
        if [ -e "$LEGACY_DIR/sealforge.crt" ] || [ -e "$LEGACY_DIR/sealforge.key" ]; then
            [ -f "$LEGACY_DIR/sealforge.crt" ] && [ -f "$LEGACY_DIR/sealforge.key" ] \
                || die "legacy sealforge.crt/sealforge.key input is incomplete"
            validate_pair "$LEGACY_DIR/sealforge.crt" "$LEGACY_DIR/sealforge.key" "legacy TLS certificate"
            install_active "$LEGACY_DIR/sealforge.crt" "$LEGACY_DIR/sealforge.key" false
            echo "Imported the existing sealforge.crt/sealforge.key into the managed store."
            exit 0
        fi
        generate_self_signed
        ;;
    status)
        if [ ! -f "$ACTIVE_CERT" ] || [ ! -f "$ACTIVE_KEY" ]; then
            echo "No active TLS certificate. The next start generates a self-signed certificate."
            [ -f "$STATE_FILE" ] && echo "WARNING: the store is marked initialized but the active pair is missing."
            exit 0
        fi
        echo "Certificate: $ACTIVE_CERT"
        echo "Subject:     $(openssl x509 -in "$ACTIVE_CERT" -noout -subject | sed 's/^subject= *//')"
        echo "Issuer:      $(openssl x509 -in "$ACTIVE_CERT" -noout -issuer | sed 's/^issuer= *//')"
        echo "Not before:  $(openssl x509 -in "$ACTIVE_CERT" -noout -startdate | sed 's/^notBefore=//')"
        echo "Not after:   $(openssl x509 -in "$ACTIVE_CERT" -noout -enddate | sed 's/^notAfter=//')"
        echo "SAN:         $(openssl x509 -in "$ACTIVE_CERT" -noout -ext subjectAltName 2>/dev/null | tail -n +2 | tr -d '\n' | sed 's/^ *//')"
        if is_self_signed "$ACTIVE_CERT"; then
            echo "Type:        self-signed"
        else
            echo "Type:        CA-issued"
        fi
        echo "SHA-256:     $(fingerprint_of "$ACTIVE_CERT")"
        if [ -f "$PENDING_DIR/request.csr" ]; then
            echo "Pending CSR: $PENDING_DIR/request.csr"
        else
            echo "Pending CSR: none"
        fi
        ;;
    fingerprint)
        [ -f "$ACTIVE_CERT" ] || die "no active TLS certificate"
        fingerprint_of "$ACTIVE_CERT"
        ;;
    mode)
        [ -f "$ACTIVE_CERT" ] || die "no active TLS certificate"
        if is_self_signed "$ACTIVE_CERT"; then echo "self-signed"; else echo "ca-issued"; fi
        ;;
    import)
        cert=""; key=""; ca=""
        while [ "$#" -gt 0 ]; do
            case "$1" in
                --cert) cert="${2:?--cert needs a path}"; shift 2 ;;
                --key) key="${2:?--key needs a path}"; shift 2 ;;
                --ca) ca="${2:?--ca needs a path}"; shift 2 ;;
                *) die "unknown import option: $1" ;;
            esac
        done
        [ -n "$cert" ] && [ -n "$key" ] || die "import needs --cert and --key"
        lock_store
        validate_pair "$cert" "$key" "supplied TLS certificate"
        [ -n "$ca" ] && verify_against_ca "$cert" "$ca"
        install_active "$cert" "$key"
        echo "Active TLS certificate replaced: $(fingerprint_of "$ACTIVE_CERT")"
        ;;
    csr)
        lock_store
        mkdir -p "$PENDING_DIR"
        chmod 700 "$PENDING_DIR"
        target_host=$(host)
        entry=$(san_entry "$target_host")
        # Only one pending request is kept; another run replaces it with a new key.
        rm -f "$PENDING_DIR/key.pem" "$PENDING_DIR/request.csr"
        openssl req -new -newkey rsa:3072 -sha256 -nodes \
            -keyout "$PENDING_DIR/key.pem" -out "$PENDING_DIR/request.csr" \
            -subj "/CN=$target_host" -addext "subjectAltName=$entry" >/dev/null 2>&1 \
            || die "CSR generation failed"
        chmod 600 "$PENDING_DIR/key.pem"
        chmod 644 "$PENDING_DIR/request.csr"
        cat "$PENDING_DIR/request.csr"
        ;;
    install-response)
        cert=""; ca=""
        while [ "$#" -gt 0 ]; do
            case "$1" in
                --cert) cert="${2:?--cert needs a path}"; shift 2 ;;
                --ca) ca="${2:?--ca needs a path}"; shift 2 ;;
                *) die "unknown install-response option: $1" ;;
            esac
        done
        [ -n "$cert" ] || die "install-response needs --cert"
        lock_store
        [ -f "$PENDING_DIR/key.pem" ] || die "no pending CSR; run the CSR step first"
        validate_pair "$cert" "$PENDING_DIR/key.pem" "signed certificate chain"
        [ -n "$ca" ] && verify_against_ca "$cert" "$ca"
        install_active "$cert" "$PENDING_DIR/key.pem"
        rm -f "$PENDING_DIR/key.pem" "$PENDING_DIR/request.csr"
        echo "Signed TLS certificate installed: $(fingerprint_of "$ACTIVE_CERT")"
        ;;
    rollback)
        lock_store
        [ -f "$PREVIOUS_DIR/fullchain.pem" ] && [ -f "$PREVIOUS_DIR/key.pem" ] \
            || die "no previous TLS certificate to restore"
        tmp_dir=$(mktemp -d "$CERT_DIR/.rollback.XXXXXX")
        cp "$PREVIOUS_DIR/fullchain.pem" "$tmp_dir/fullchain.pem"
        cp "$PREVIOUS_DIR/key.pem" "$tmp_dir/key.pem"
        validate_pair "$tmp_dir/fullchain.pem" "$tmp_dir/key.pem" "previous TLS certificate"
        rm -rf "$PREVIOUS_DIR"
        install_active "$tmp_dir/fullchain.pem" "$tmp_dir/key.pem" false
        rm -rf "$tmp_dir"
        echo "Previous TLS certificate restored: $(fingerprint_of "$ACTIVE_CERT")"
        ;;
    *)
        echo "Usage: sealforge-tls.sh {ensure|status|fingerprint|mode|host|import|csr|install-response|rollback}" >&2
        exit 2
        ;;
esac
