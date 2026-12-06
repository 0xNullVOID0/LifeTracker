#pragma once

#define WIFI_SSID "YOUR_SSID"
#define WIFI_PASSWORD "YOUR_PASSWORD"
#define DEVICE_ID "ESP32RoomClimate"

// Log POST results and measurement JSON on Serial. On by default in local builds.
// #define CLIMATE_SERIAL_DEBUG 1

// Use an empty endpoint to disable production (for local-only or staging-only testing).
#define API_ENDPOINT "https://YOUR_PRODUCTION_HOST/api/room-climate"
#define API_KEY "YOUR_SECRET_API_KEY"
#define API_CA_CERT "" // PEM root CA for this hostname; replace before it expires

// Uncomment all three settings per optional destination. Use separate keys.
// #define STAGING_API_ENDPOINT "https://YOUR_STAGING_HOST/api/room-climate"
// #define STAGING_API_KEY "YOUR_STAGING_API_KEY"
// #define STAGING_API_CA_CERT "" // PEM root CA

// Use a LAN-reachable HTTPS hostname (e.g. a reverse proxy in front of port 5072).
// localhost on the ESP32 refers to the ESP32, not your computer.
// #define LOCAL_API_ENDPOINT "https://YOUR_LOCAL_HOST/api/room-climate"
// #define LOCAL_API_KEY "YOUR_LOCAL_API_KEY"
// #define LOCAL_API_CA_CERT "" // PEM root CA

// Optional destinations start disabled. Configure all three to enable HTTPS POST
// on port 8443. Use a random token (at least 32 characters) separate from ingest keys.
// Provision a PEM server certificate for the ESP32's LAN hostname and its PEM private key.
// Trust the certificate's issuing CA on the client. Do not expose port 8443 to the internet.
// #define ADMIN_TOKEN ""
// #define ADMIN_TLS_CERT ""
// #define ADMIN_TLS_KEY ""
