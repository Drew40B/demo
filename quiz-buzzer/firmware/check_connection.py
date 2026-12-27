"""Checks that this buzzer can connect to the broker with its own certificate.

Runs on a Pico 2 W, and also in MicroPython on Linux, where it uses the computer's own network and clock.
See README.md in this folder for how to run it.
"""

import ssl
import sys
import time

from umqtt.simple import MQTTClient

import config

# The broker's certificate always has this name, wherever the broker runs.
BROKER_NAME = "mqtt.quizbuzzer.internal"
CERTIFICATES = "certificates/" + config.BUZZER_ID


def connect_wifi():
    import network

    wifi = network.WLAN(network.STA_IF)
    wifi.active(True)
    wifi.connect(config.WIFI_NAME, config.WIFI_PASSWORD)
    for _ in range(30):
        if wifi.isconnected():
            print("Wi-Fi connected:", wifi.ifconfig()[0])
            return
        time.sleep(1)
    raise RuntimeError("Wi-Fi did not connect. Check the name and password, and that it is 2.4 GHz.")


def set_clock():
    """The Pico forgets the time when it loses power, and needs it to check certificate dates."""
    import ntptime

    for attempt in range(5):
        try:
            ntptime.settime()
            print("Clock set:", time.gmtime()[:6])
            return
        except OSError as error:
            print("Clock attempt", attempt + 1, "failed:", error)
            time.sleep(2)
    raise RuntimeError("Could not get the time from the network.")


def read(name):
    with open(CERTIFICATES + "/" + name, "rb") as file:
        return file.read()


class BrokerTls:
    """Encrypts the connection, with both sides checking each other's certificate.

    The MQTT library checks for the name it connects to, which is often an IP address. This checks for the
    broker's fixed name instead, so the address can change without needing a new certificate.
    """

    def __init__(self):
        self._context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        self._context.verify_mode = ssl.CERT_REQUIRED
        self._context.load_verify_locations(cadata=read("ca.crt.der"))
        self._context.load_cert_chain(read("tls.crt.der"), read("tls.key.der"))

    def wrap_socket(self, sock, server_hostname=None):
        return self._context.wrap_socket(sock, server_hostname=BROKER_NAME)


def main():
    if sys.platform == "rp2":
        connect_wifi()
        set_clock()

    topic = "buzzers/" + config.BUZZER_ID
    client = MQTTClient(
        config.BUZZER_ID, config.BROKER_ADDRESS, port=config.BROKER_PORT, keepalive=30, ssl=BrokerTls()
    )
    client.set_callback(lambda name, message: print("Received", name, message))
    client.connect()
    print("Connected to the broker as", config.BUZZER_ID)

    # Both wait for a reply, so reaching the end means that the connection works in both directions. It does not mean
    # that the topics are allowed, because the broker replies even when it refuses a message.
    client.subscribe(topic + "/state", qos=1)
    client.publish(topic + "/status", "online", qos=1)
    client.disconnect()
    print("OK")


main()
