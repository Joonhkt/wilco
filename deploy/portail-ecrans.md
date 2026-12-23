# Client portal screens: turning them on by hand (beta)

The client screens of the portal (sign-in, home, server page, requests) stay **off** until they are given a certificate.
The core does not push one (it only issues the certificates of the `/sync` link): for the beta, the operator sets it by hand.
Nothing to do on the core side nor in Settings.

## What you need

| Variable of the `portail` service | Content |
|---|---|
| `Portail__Ecrans__Certificat` | Path, inside the container, of the screens certificate (PEM, with the chain if there is an intermediate CA) |
| `Portail__Ecrans__Cle` | Path, inside the container, of its private key (PEM, **unencrypted**: there is no password variable) |
| `Portail__ProxysDeConfiance` | Optional: address(es) or network(s) of the reverse proxy in front of the screens, separated by commas |
| `Portail__Sync__ValiditeRestaurationMinutes` | Optional: how long to wait for the outcome of an in-place restore before calling it too old (360 min) |
| `Portail__Ecrans__PagesParMinute` | Optional: pages per minute for a signed-in person, beyond which requests are refused (120) |

- The first two go together: a certificate without a key stops the whole portal at startup (`/sync` link included).
- The screens listen over HTTPS on port 8443 of the container, published on `WILCO_PORTAIL_PORT` (8444 by default).

## 1. The certificate

An ordinary TLS server certificate, **unrelated to the core's internal CA**: neither the core nor the `/sync` link checks it, only
the browsers or the reverse proxy that reach the screens.

- Name: the DNS name used to reach the portal, in the *Subject Alternative Name* (`DNS:portail.example.com`).
- Key: ECDSA P-256, or RSA 2048 bits at least; "server authentication" usage.
- Signed by:
  - **Behind a Traefik reverse proxy**: Traefik shows clients its public certificate (Let's Encrypt) and reaches the portal over
    HTTPS. The screens certificate can be self-signed: give it to Traefik as a trusted CA (see § 4). No
    `insecureSkipVerify`.
  - **Screens reached directly by browsers**: a certificate from a public CA (or from the company's CA if only its computers
    connect to it), `fullchain` file.

Self-signed, on the wilco host, in the folder of `docker-compose.yml`:

```sh
mkdir -p portail-ecrans && cd portail-ecrans
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 365 \
  -subj "/CN=portail.example.com" -addext "subjectAltName=DNS:portail.example.com" \
  -addext "extendedKeyUsage=serverAuth" -keyout ecrans.key -out ecrans.crt
sudo chown 1654:1654 ecrans.crt ecrans.key   # app user of the container (uid 1654)
sudo chmod 444 ecrans.crt && sudo chmod 400 ecrans.key
```

Write down the end date (`openssl x509 -in ecrans.crt -noout -enddate`): wilco does not watch this certificate.

## 2. Mounting it in the portal

In a `docker-compose.override.yml` next to `docker-compose.yml` (read automatically by `docker compose`, kept at every update):

```yaml
services:
  portail:
    volumes:
      - ./portail-ecrans:/ecrans:ro
    environment:
      Portail__Ecrans__Certificat: /ecrans/ecrans.crt
      Portail__Ecrans__Cle: /ecrans/ecrans.key
      Portail__ProxysDeConfiance: 192.0.2.10   # address of the reverse proxy as seen by the portal
```

Then: `docker compose up -d portail`.

## 3. The trusted proxy

Sign-in is limited to 10 reads per minute and per address. Behind a proxy, without `Portail__ProxysDeConfiance`, everyone
has the proxy's address and people block each other.

- With the variable, the forwarded address (`X-Forwarded-For`, last entry, the one added by the proxy) counts, **only** if the
  request comes from an address or network of the list; any other source keeps its own address, even with a made-up header.
- Set the address **seen by the portal**: with Docker port publishing this is normally the proxy's; if Docker goes through its
  `userland-proxy` (IPv6), it is the gateway of the Docker network.
- Empty: only the loopback is trusted.
- An unreadable entry is ignored, and `docker compose logs portail` says so.

## 4. Traefik in front of the screens (dynamic configuration file)

```yaml
http:
  serversTransports:
    wilco-portail:
      serverName: portail.example.com
      rootCAs: [ /etc/traefik/certs/wilco-ecrans.crt ]   # copy of ecrans.crt (not the key)
  services:
    wilco-portail:
      loadBalancer:
        serversTransport: wilco-portail
        servers:
          - url: https://<wilco host>:8444
```

In the firewall of the wilco host, open 8444 to Traefik only.

## 5. Checking

1. `docker compose logs portail`: no line saying « certificat des écrans illisible » (unreadable screens certificate), nor
   « Portail:Identite:Mode inconnu » (unknown mode). The logs are in French.
2. From the host: `curl -sk -o /dev/null -w '%{http_code}\n' https://localhost:8444/signin` returns `200` (or `302` to Microsoft
   if the clients directory has been pushed). Before: connection refused.
3. Certificate served: `openssl s_client -connect localhost:8444 -servername portail.example.com </dev/null 2>/dev/null | openssl x509 -noout -subject -enddate`.
4. Through Traefik: `https://portail.example.com/signin` opens in a browser, without a warning.
5. Proxy: 11 quick reloads of `/signin` from one computer are refused as too many requests; another computer, at the same time, still
   gets in. Otherwise, the address set in `Portail__ProxysDeConfiance` is not the one the portal sees.

## Renewing, removing

- Renew: replace `ecrans.crt` and `ecrans.key` (same permissions), copy the new `ecrans.crt` to Traefik, then
  `docker compose restart portail` (the screens certificate is only read at startup).
- Remove: take the two variables out of `docker-compose.override.yml`, then `docker compose up -d portail`: screens off,
  `/sync` link untouched.
