# Fake Active Directory of the demo "with sign-in page" (docker-compose.yml, demo-connexion profile): pre-filled OpenLDAP, LDAPS and StartTLS
# with a demo certificate. Also creates the demo authority and the certificates of the fake OpenID provider. Never in production.
FROM alpine:3.22
RUN apk add --no-cache openldap openldap-back-mdb openldap-clients openssl ca-certificates
COPY slapd.conf /etc/openldap/slapd.conf
COPY annuaire.ldif start.sh /opt/annuaire/
RUN chmod 755 /opt/annuaire/start.sh && mkdir -p /run/openldap /var/lib/openldap/openldap-data
EXPOSE 389 636
HEALTHCHECK --interval=5s --timeout=3s --retries=20 CMD ldapsearch -x -H ldap://localhost -b "" -s base namingContexts >/dev/null || exit 1
ENTRYPOINT ["/opt/annuaire/start.sh"]
