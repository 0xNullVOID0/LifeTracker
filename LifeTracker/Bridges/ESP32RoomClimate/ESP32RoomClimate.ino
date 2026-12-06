#include <Arduino.h>
#include <SensirionI2cScd4x.h>
#include <Wire.h>
#include <WiFi.h>
#include <WiFiClientSecure.h>
#include <HTTPClient.h>
#include <ArduinoJson.h>
#include <esp_sntp.h>
#include <esp_timer.h>
#include <freertos/FreeRTOS.h>
#include <freertos/queue.h>
#include <freertos/task.h>
#include <atomic>
#include <cmath>
#include <time.h>
#include "secrets.h"
#if __has_include("secrets.local.h")
#include "secrets.local.h"
#ifndef CLIMATE_SERIAL_DEBUG
#define CLIMATE_SERIAL_DEBUG 1
#endif
#endif

#if defined(ADMIN_TOKEN) && defined(ADMIN_TLS_CERT) && defined(ADMIN_TLS_KEY)
#include <esp_https_server.h>
#define CLIMATE_ADMIN_ENABLED
#endif

#ifndef API_CA_CERT
#define API_CA_CERT ""
#endif

struct Destination {
    const char* name;
    const char* endpoint;
    const char* key;
    const char* ca;
    const char* adminPath;
    int64_t enabledUntilUs;
    int64_t retryAfterUs;
    bool allowHttp;
};

Destination destinations[] = {
    {"production", API_ENDPOINT, API_KEY, API_CA_CERT, nullptr, INT64_MAX, 0, false},
#ifdef STAGING_API_ENDPOINT
    {"staging", STAGING_API_ENDPOINT, STAGING_API_KEY, STAGING_API_CA_CERT, "/admin/destinations/staging", 0, 0, false},
#endif
#ifdef LOCAL_API_ENDPOINT
#ifdef CLIMATE_LOCAL_HTTP_DEV
    {"local", LOCAL_API_ENDPOINT, LOCAL_API_KEY, "", "/admin/destinations/local", INT64_MAX, 0, true},
#else
    {"local", LOCAL_API_ENDPOINT, LOCAL_API_KEY, LOCAL_API_CA_CERT, "/admin/destinations/local", 0, 0, false},
#endif
#endif
};

struct ClimatePayload {
    char json[256];
    size_t length;
};

constexpr unsigned long sensorPollInterval = 1000; // SCD41 produces a reading about every 5 seconds
constexpr unsigned long windowInterval = 15000;
constexpr unsigned long sensorStallTimeout = 30000;
constexpr unsigned long sensorRetryInterval = 10000;
constexpr uint16_t httpTimeoutMs = 3000;
constexpr int64_t optionalHostBackoffUs = 30LL * 1000000;
constexpr float temperatureOffset = 7.00f; // Preserve the device's existing calibration
constexpr time_t earliestValidUtc = 1704067200; // 2024-01-01 UTC, guard against an unset clock

SensirionI2cScd4x sensor;
QueueHandle_t deliveryQueue = nullptr;
std::atomic<bool> clockSynchronized{false};
portMUX_TYPE destinationLock = portMUX_INITIALIZER_UNLOCKED;
bool sensorRunning = false;
unsigned long lastSensorAttempt = 0;
unsigned long lastSensorPoll = 0;
unsigned long lastGoodReading = 0;
unsigned long windowStart = 0;

// vars for storing climate sums to calc average
int sampleCount = 0;
long sumCo2 = 0;
double sumTemp = 0.0;
double sumHumidity = 0.0;

void onTimeSync(struct timeval*) {
    clockSynchronized.store(true);
}

bool sendPayload(const Destination& destination, ClimatePayload& payload) {
    bool useHttp = destination.allowHttp && strncmp(destination.endpoint, "http://", 7) == 0;
    bool useHttps = strncmp(destination.endpoint, "https://", 8) == 0 && destination.ca[0];
    if ((!useHttp && !useHttps) || !destination.key[0]) {
        Serial.printf("%s: Invalid endpoint, missing CA or API key; skipped\n", destination.name);
        return false;
    }

    if (WiFi.status() != WL_CONNECTED) {
        Serial.printf("%s: WiFi offline; reading not sent\n", destination.name);
        return false;
    }

    WiFiClient plainClient;
    WiFiClientSecure secureClient;
    if (useHttps) {
        secureClient.setCACert(destination.ca);
        secureClient.setHandshakeTimeout(3);
    }
    NetworkClient& client = useHttp ? plainClient : static_cast<NetworkClient&>(secureClient);

    HTTPClient http;
    http.setConnectTimeout(httpTimeoutMs);
    http.setTimeout(httpTimeoutMs);
    http.setFollowRedirects(HTTPC_DISABLE_FOLLOW_REDIRECTS);
    if (!http.begin(client, destination.endpoint)) {
        Serial.printf("%s: Could not initialize POST request\n", destination.name);
        return false;
    }

    http.addHeader("Content-Type", "application/json");
    http.addHeader("X-Device-ID", DEVICE_ID);
    http.addHeader("X-API-Key", destination.key);
#if CLIMATE_SERIAL_DEBUG
    unsigned long startedAt = millis();
#endif
    int status = http.POST(reinterpret_cast<uint8_t*>(payload.json), payload.length);
#if CLIMATE_SERIAL_DEBUG
    Serial.printf("%s: POST status=%d elapsed=%lu ms payload=%.*s\n", destination.name, status,
                  millis() - startedAt, static_cast<int>(payload.length), payload.json);
#endif
    http.end();

    if (status != 200 && status != 201) {
        Serial.printf("%s: Delivery not confirmed (HTTP/transport status %d)\n", destination.name, status);
        return false;
    }
    return true;
}

#ifdef CLIMATE_ADMIN_ENABLED
esp_err_t updateDestination(httpd_req_t* request) {
    constexpr char expected[] = "Bearer " ADMIN_TOKEN;
    char authorization[sizeof(expected)]{};
    unsigned int mismatch = 0;
    if (httpd_req_get_hdr_value_str(request, "Authorization", authorization, sizeof(authorization)) == ESP_OK) {
        for (size_t i = 0; i < sizeof(expected); ++i) mismatch |= authorization[i] ^ expected[i];
    } else {
        mismatch = 1;
    }
    if (mismatch) {
        httpd_resp_set_status(request, "401 Unauthorized");
        httpd_resp_set_hdr(request, "WWW-Authenticate", "Bearer");
        return httpd_resp_sendstr(request, "Unauthorized");
    }

    auto* destination = static_cast<Destination*>(request->user_ctx);
    constexpr char invalidBody[] = "Expected on, off, or 0 to 3600 seconds";
    char body[4];
    if (request->content_len == 0 || request->content_len > sizeof(body)) {
        return httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, invalidBody);
    }
    size_t received = 0;
    while (received < request->content_len) {
        int count = httpd_req_recv(request, body + received, request->content_len - received);
        if (count <= 0) return ESP_FAIL;
        received += count;
    }
    bool alwaysOn = received == 2 && memcmp(body, "on", 2) == 0;
    bool turnOff = received == 3 && memcmp(body, "off", 3) == 0;
    unsigned int seconds = 0;
    if (!alwaysOn && !turnOff) {
        for (size_t i = 0; i < received; ++i) {
            if (body[i] < '0' || body[i] > '9') {
                return httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, invalidBody);
            }
            seconds = seconds * 10 + body[i] - '0';
        }
        if (seconds > 3600) {
            return httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, invalidBody);
        }
    }

    int64_t deadline = alwaysOn ? INT64_MAX : (seconds ? esp_timer_get_time() + seconds * 1000000LL : 0);
    portENTER_CRITICAL(&destinationLock);
    destination->enabledUntilUs = deadline;
    destination->retryAfterUs = 0;
    portEXIT_CRITICAL(&destinationLock);

    if (seconds) {
        Serial.printf("%s: Admin delivery enabled for %u seconds\n", destination->name, seconds);
    } else {
        Serial.printf("%s: Admin delivery %s until reboot or another command\n", destination->name,
                      alwaysOn ? "enabled" : "disabled");
    }
    httpd_resp_set_status(request, "204 No Content");
    return httpd_resp_send(request, nullptr, 0);
}

void startDestinationAdmin() {
    static constexpr char certPem[] = ADMIN_TLS_CERT;
    static constexpr char keyPem[] = ADMIN_TLS_KEY;
    static_assert(sizeof(ADMIN_TOKEN) >= 33, "Use a random admin token of at least 32 characters");
    static_assert(sizeof(certPem) > 1 && sizeof(keyPem) > 1, "Configure the admin TLS certificate and key");

    bool hasOptionalHost = false;
    for (const auto& destination : destinations) {
        if (destination.adminPath && destination.endpoint[0]) hasOptionalHost = true;
    }
    if (!hasOptionalHost) return;

    httpd_ssl_config_t config = HTTPD_SSL_CONFIG_DEFAULT();
    config.port_secure = 8443;
    config.httpd.max_open_sockets = 1;
    config.httpd.recv_wait_timeout = 2;
    config.httpd.send_wait_timeout = 2;
    config.servercert = reinterpret_cast<const uint8_t*>(certPem);
    config.servercert_len = sizeof(certPem);
    config.prvtkey_pem = reinterpret_cast<const uint8_t*>(keyPem);
    config.prvtkey_len = sizeof(keyPem);

    httpd_handle_t server = nullptr;
    if (httpd_ssl_start(&server, &config) != ESP_OK) {
        Serial.println("Could not start destination admin HTTPS server");
        return;
    }
    for (auto& destination : destinations) {
        if (!destination.adminPath || !destination.endpoint[0]) continue;
        httpd_uri_t route{};
        route.uri = destination.adminPath;
        route.method = HTTP_POST;
        route.handler = updateDestination;
        route.user_ctx = &destination;
        if (httpd_register_uri_handler(server, &route) != ESP_OK) {
            httpd_ssl_stop(server);
            Serial.println("Could not register destination admin routes");
            return;
        }
    }
    Serial.printf("Destination admin HTTPS listening at %s:8443\n", WiFi.localIP().toString().c_str());
}
#endif

void deliverReadings(void*) {
    WiFi.mode(WIFI_STA);
    WiFi.setAutoReconnect(true);
    WiFi.begin(WIFI_SSID, WIFI_PASSWORD);
    sntp_set_time_sync_notification_cb(onTimeSync);
    configTime(0, 0, "pool.ntp.org");

    ClimatePayload payload;
    unsigned long lastReconnect = millis();
#ifdef CLIMATE_ADMIN_ENABLED
    bool adminStarted = false;
#endif
    for (;;) {
#ifdef CLIMATE_ADMIN_ENABLED
        if (!adminStarted && WiFi.status() == WL_CONNECTED) {
            adminStarted = true;
            startDestinationAdmin();
        }
#endif
        if (xQueueReceive(deliveryQueue, &payload, pdMS_TO_TICKS(1000)) == pdTRUE) {
            for (auto& destination : destinations) {
                if (!destination.endpoint[0]) continue;
                if (!destination.adminPath) {
                    sendPayload(destination, payload);
                    continue;
                }

                int64_t nowUs = esp_timer_get_time();
                portENTER_CRITICAL(&destinationLock);
                int64_t enabledUntilUs = destination.enabledUntilUs;
                bool ready = nowUs < enabledUntilUs && nowUs >= destination.retryAfterUs;
                portEXIT_CRITICAL(&destinationLock);
                if (ready && !sendPayload(destination, payload)) {
                    int64_t retryAfterUs = esp_timer_get_time() + optionalHostBackoffUs;
                    portENTER_CRITICAL(&destinationLock);
                    if (destination.enabledUntilUs == enabledUntilUs) destination.retryAfterUs = retryAfterUs;
                    portEXIT_CRITICAL(&destinationLock);
                }
            }
        }

        unsigned long now = millis();
        if (WiFi.status() == WL_CONNECTED) {
            lastReconnect = now;
        } else if (now - lastReconnect >= sensorStallTimeout) {
            lastReconnect = now;
            WiFi.reconnect();
        }
    }
}

void startSensor() {
    lastSensorAttempt = millis();
    // The sensor may still be measuring after an ESP32 reset; wakeUp can NACK.
    sensor.wakeUp();
    sensor.stopPeriodicMeasurement();
    int16_t error = sensor.reinit();
    if (error == 0) error = sensor.setTemperatureOffset(temperatureOffset);
    if (error == 0) error = sensor.startPeriodicMeasurement();
    sensorRunning = error == 0;
    lastGoodReading = millis();

    if (!sensorRunning) {
        Serial.printf("SCD41 initialization failed (%d); will retry\n", error);
    }
}

void pollSensor(unsigned long now) {
    if (!sensorRunning) {
        if (now - lastSensorAttempt >= sensorRetryInterval) startSensor();
        return;
    }

    if (now - lastSensorPoll < sensorPollInterval) return;
    lastSensorPoll = now;

    bool ready = false;
    uint16_t co2 = 0;
    float temperature = 0.0f;
    float humidity = 0.0f;
    int16_t error = sensor.getDataReadyStatus(ready);
    if (error == 0 && ready) error = sensor.readMeasurement(co2, temperature, humidity);

    if (error == 0 && ready && co2 != 0 && std::isfinite(temperature) &&
        std::isfinite(humidity) && humidity >= 0.0f && humidity <= 100.0f) {
        lastGoodReading = now;
        sumCo2 += co2;
        sumTemp += temperature;
        sumHumidity += humidity;
        sampleCount++;
    } else if (now - lastGoodReading >= sensorStallTimeout) {
        Serial.printf("SCD41: No valid reading in 30s (last error %d); will reinitialize\n", error);
        sensorRunning = false;
        lastSensorAttempt = now;
    }
}

void finishWindow(time_t measuredAt) {
    if (sampleCount == 0) {
        Serial.println("No valid samples in measurement window");
        return;
    }

    struct tm utc;
    char timestamp[32];
    if (!clockSynchronized.load() || measuredAt < earliestValidUtc || !gmtime_r(&measuredAt, &utc) ||
        !strftime(timestamp, sizeof(timestamp), "%Y-%m-%dT%H:%M:%SZ", &utc)) {
        Serial.println("UTC clock unavailable; measurement discarded");
        return;
    }

    JsonDocument json;
    json["Timestamp"] = timestamp;
    json["CO2"] = (sumCo2 + sampleCount / 2) / sampleCount;
    json["temperature"] = sumTemp / sampleCount;
    json["humidity"] = sumHumidity / sampleCount;

    ClimatePayload payload{};
    payload.length = serializeJson(json, payload.json, sizeof(payload.json));
    if (json.overflowed() || payload.length == 0 || payload.length >= sizeof(payload.json)) {
        Serial.println("Could not serialize measurement");
    } else if (!deliveryQueue || xQueueSend(deliveryQueue, &payload, 0) != pdTRUE) {
        Serial.println("Delivery unavailable or busy; measurement discarded");
    }
}

void setup() {
    Serial.begin(115200);
    Wire.begin();
    sensor.begin(Wire, SCD41_I2C_ADDR_62);
    startSensor();
    windowStart = millis();

    deliveryQueue = xQueueCreate(1, sizeof(ClimatePayload));
    if (deliveryQueue && xTaskCreate(deliverReadings, "climate-delivery", 12288, nullptr, 1, nullptr) != pdPASS) {
        vQueueDelete(deliveryQueue);
        deliveryQueue = nullptr;
    }
    if (!deliveryQueue) Serial.println("Could not start delivery task");
}

void loop() {
    unsigned long now = millis();
    pollSensor(now);
    
    if (now - windowStart >= windowInterval) {
        windowStart = now;
        finishWindow(time(nullptr));
        // Reset sums for next batch
        sumCo2 = 0;
        sumTemp = 0.0;
        sumHumidity = 0.0;
        sampleCount = 0;
    }
    delay(10);
}
