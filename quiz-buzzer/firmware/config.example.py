# Copy this file to config.py, which git ignores, and fill it in.

# The Pico 2 W supports 2.4 GHz Wi-Fi only.
WIFI_NAME = "my-network"
WIFI_PASSWORD = "my-password"

# Issued with: docker compose run --rm buzzer-certificate pico-01
BUZZER_ID = "pico-01"

# Where the broker is, for example the laptop's IP address on this Wi-Fi network.
BROKER_ADDRESS = "192.168.1.10"
BROKER_PORT = 8883
