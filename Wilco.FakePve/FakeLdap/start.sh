#!/bin/sh
# Fake directory: demo authority and certificates (/certs volume, shared with the fake services and the API), directory filled at the first
# start of the container, then slapd over LDAP (StartTLS) and LDAPS.
set -eu
CERTS=/certs
mkdir -p "$CERTS"

# "Example Demo CA" authority and server certificate (ldap.example.com, sso.example.com); redone if missing or expiring within 30 days.
if [ ! -s "$CERTS/server.crt" ] || ! openssl x509 -checkend 2592000 -noout -in "$CERTS/server.crt" >/dev/null 2>&1; then
    cd "$CERTS"
    openssl req -x509 -new -newkey rsa:2048 -nodes -sha256 -days 3650 -keyout ca.key -out ca.crt \
        -subj "/O=Example/CN=Example Demo CA" -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" 2>/dev/null
    openssl req -new -newkey rsa:2048 -nodes -keyout server.key -out server.csr -subj "/O=Example/CN=ldap.example.com" 2>/dev/null
    printf 'subjectAltName=DNS:ldap.example.com,DNS:sso.example.com\nbasicConstraints=CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=serverAuth\n' > server.ext
    openssl x509 -req -sha256 -days 825 -in server.csr -CA ca.crt -CAkey ca.key -CAcreateserial -out server.crt -extfile server.ext 2>/dev/null
    # Key that signs the tokens of the fake OpenID provider.
    openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out sso-signing.key 2>/dev/null
    # API trust (.NET: SSL_CERT_FILE): system authorities, plus the demo one.
    cat /etc/ssl/certs/ca-certificates.crt ca.crt > ca-bundle.crt
    rm -f server.csr server.ext ca.srl
    # Demo only: readable by the fake services (user app).
    chmod 644 ca.crt ca-bundle.crt server.crt server.key sso-signing.key
    chmod 600 ca.key
    echo "Demo certificates created (Example Demo CA)"
fi

if [ ! -f /var/lib/openldap/openldap-data/data.mdb ]; then
    people=$(slappasswd -s "${DEMO_PASSWORD:-demo}")
    bind=$(slappasswd -s "${LDAP_BIND_PASSWORD:-demo-annuaire}")
    sed -e "s|@PASSWORD@|$people|" -e "s|@BIND_PASSWORD@|$bind|" /opt/annuaire/annuaire.ldif | slapadd -q -f /etc/openldap/slapd.conf
    echo "Demo directory filled (dc=example,dc=local)"
fi

exec slapd -d 0 -h "ldap:/// ldaps:///" -f /etc/openldap/slapd.conf
