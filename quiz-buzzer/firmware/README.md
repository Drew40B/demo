# Buzzer firmware

For now, this folder holds only a check that a Pico 2 W can connect to the broker with its own certificate.

## Check the connection

1. **Start the broker on the laptop itself**, from the `quiz-buzzer` folder: `docker compose up`. Inside the devcontainer, port 8883 is not reachable from other devices. The laptop's firewall must allow port 8883.
2. **Issue the certificate:** `docker compose run --rm buzzer-certificate pico-01`. This writes to `firmware/certificates/pico-01`, which git ignores.
3. **Configure:** copy `config.example.py` to `config.py` and fill it in.
4. **Install MicroPython** for the Pico 2 W on the board, and `mpremote` on the laptop: `pip install mpremote`.
5. **Copy the files and run the check**, from the `firmware` folder:

   ```sh
   mpremote mip install umqtt.simple@1.8.1
   mpremote cp -r certificates config.py :
   mpremote run check_connection.py
   ```

It prints `OK` if the broker accepted the connection. It does not check which topics the buzzer may use. The certificate and the CA must come from the same `docker compose` project: if its volumes are deleted, issue the buzzer's certificate again.
