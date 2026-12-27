# Quiz Buzzer: design

A live quiz game with physical and emulated buzzers. Each player has either a Raspberry Pi Pico 2 W with a button and an LED, or an **emulated buzzer** in any browser. A host reads out a question and opens the round. The first valid press wins the chance to answer and lights up that player's buzzer.

The game is deliberately simple. The interesting part is what sits behind it: **a service can be stopped in the middle of a game without losing a score.**

> **Status:** design complete, implementation not started. The code currently in this folder is an early draft that will be replaced.

## Contents

1. [Goals](#1-goals)
2. [Gameplay](#2-gameplay)
3. [Architecture](#3-architecture)
4. [Messages and data](#4-messages-and-data)
5. [Choosing a winner](#5-choosing-a-winner)
6. [Handling failures](#6-handling-failures)
7. [Security](#7-security)
8. [Networking](#8-networking)
9. [Running and deploying](#9-running-and-deploying)
10. [Build plan](#10-build-plan)
11. [Decisions and trade-offs](#11-decisions-and-trade-offs)

## 1. Goals

- Recover from a stopped service without losing scores, and prove it with an automated test.
- Give each service one clear responsibility.
- Encrypt all network traffic and verify the identity of every device and service.
- Run the same services on a laptop and in the cloud.
- Let anyone try the game online, without hardware.

| Technology | Role |
|---|---|
| C# / .NET | All services and the web app |
| MicroPython | Buzzer firmware |
| MQTT (Mosquitto) | Messages to and from buzzers |
| gRPC | Calls between services |
| Redis | Game state and scores |
| Docker Compose | Local development |
| Kubernetes, Terraform | Cloud deployment on Azure |
| GitHub Actions | Tests, checks and deployment |

**Not in version 1:** player accounts, a question bank, native phone apps and game history.

## 2. Gameplay

1. The host creates a game and assigns buzzers to it, giving each a player name. An online player opens the emulator page and tells the host the buzzer ID it shows. One game can mix physical and emulated buzzers, and several games can run at once.
2. The host reads a question aloud and opens the round. Earlier presses are ignored.
3. The first valid press closes the buzzers and lights up the winner's buzzer.
4. The host marks the answer:
   - **Right:** the player scores 1 point and the question ends.
   - **Wrong:** the player loses no points but is locked out for the rest of the question, and a new round opens for everyone else.
5. The question also ends if every player is locked out or the host skips it.

## 3. Architecture

```mermaid
flowchart LR
    Buzzer["Physical buzzers<br/>Pico 2 W"]
    Player["Browser<br/>online player"]
    Browser["Browser<br/>host and scoreboard"]
    Emulator["Buzzer emulator"]
    Broker["Mosquitto<br/>MQTT broker"]
    Gateway["Device gateway"]
    Web["Web app"]
    Auth["Auth service"]
    Game["Game service"]
    Redis[("Redis")]

    Buzzer <-->|MQTT over TLS| Broker
    Player <-->|HTTPS| Emulator
    Emulator <-->|MQTT over TLS| Broker
    Broker <-->|MQTT over TLS| Gateway
    Browser <-->|HTTPS| Web
    Gateway <-->|gRPC| Game
    Web <-->|gRPC| Game
    Web -->|gRPC| Auth
    Game <--> Redis
```

| Service | Owns | Does not know about |
|---|---|---|
| **Device gateway** | Translating between MQTT and gRPC | Rules and scores |
| **Game service** | Games, rounds, rules, scores and buzzer assignments | MQTT |
| **Web app** | Host controls and public scoreboard (Blazor Server) | Rules and stored data |
| **Buzzer emulator** | Buzzers that run in a browser (Blazor Server) | Games, rules and every other service |
| **Auth service** | Host login and issuing tokens | Games and buzzers |

Mosquitto and Redis are used as supplied, with configuration only.

### Buzzer emulator

The emulator stands in for hardware. Each emulated buzzer has its own MQTT connection, client certificate and topics, exactly like a Pico. Nothing else in the system can tell the difference, and the emulator has no other route to the game.

- **In a browser:** a player opens the page and is given a free buzzer from a fixed pool, such as `web-07`. The page shows its ID, a button and a light.
- **In automated tests:** a scripted mode presses buzzers without a browser.

## 4. Messages and data

### MQTT topics

| Topic | Direction | Contents |
|---|---|---|
| `buzzers/{id}/press` | Buzzer to gateway | Round ID, press ID, reaction time |
| `buzzers/{id}/state` | Gateway to buzzer | Whether the buzzer is assigned to a game, round ID, whether buzzers are open, LED state |
| `buzzers/{id}/status` | Buzzer to gateway | Online or offline |

- A **round ID** identifies one period when buzzers are open. A question can take several rounds: each wrong answer starts a new round with a new ID, so a late press from the previous round cannot count.
- `state` is a retained message: the broker keeps the latest one and sends it to a buzzer as soon as it reconnects.
- `status` uses MQTT's "last will" feature, so the broker reports a buzzer that disappears.
- Buzzers do not know which game they are in, only whether they are assigned. The game service holds that, so moving a buzzer needs no change on the device.

### gRPC

The game service offers three groups of operations:

- **Presses:** submitted by the device gateway.
- **Host actions:** create a game, assign buzzers, open a round, mark an answer and skip a question.
- **Live updates:** a stream for the gateway and web app. Each new connection starts with a full snapshot, so a client that reconnects is immediately up to date.

### Redis

Only the game service connects to Redis. It stores games, the current question and round, lockouts, scores and buzzer assignments. Redis publish/subscribe tells every running copy of the game service when something changes.

## 5. Choosing a winner

```mermaid
sequenceDiagram
    participant B as Buzzer
    participant M as Mosquitto
    participant D as Device gateway
    participant G as Game service
    participant R as Redis
    B->>M: press
    M->>D: press
    D->>G: SubmitPress
    G->>R: Claim round (atomic)
    R-->>G: Won or rejected
    G-->>D: Updated game state
    D->>M: state (LED on)
    M->>B: state (LED on)
```

The claim is a single Redis script. It checks that the round ID is current, that the round is unclaimed and that the player is not locked out, then records the winner. Redis runs the script as one indivisible step, so two presses can never both win, even with several copies of the services running.

### Known limitation: first to arrive, not first to press

Version 1 picks the first press to *reach* Redis. A player on a slow connection could press first and still lose.

A later version could add a **fairness window**: after the first press, wait about 100 ms, then choose the shortest reaction time among the presses received. Each buzzer measures its own reaction time from the moment it learns that the round is open, so the devices do not need synchronised clocks.

| | First to arrive | Fairness window |
|---|---|---|
| Result | Immediate | Delayed by about 100 ms |
| Effect of a slow connection when pressing | Can change the winner | Removed, if the press arrives within the window |
| Trust | Relies on the server only | Relies on times reported by devices and browsers |

Version 1 prepares for this in two ways: every press already includes a reaction time, which is recorded but not used, and winner selection sits behind one interface in the game service.

## 6. Handling failures

| Failure | What happens |
|---|---|
| Game service stops | It keeps no game state in memory. It restarts and continues from Redis. |
| Redis stops | It writes every change to disk before confirming it (`appendfsync always`), then reloads on restart. |
| Device gateway stops | It reconnects, gets a fresh snapshot and republishes each buzzer's state. Presses made meanwhile are lost, so players press again. |
| Mosquitto stops | Buzzers and the gateway reconnect automatically. The gateway republishes state. |
| Web app stops | Browsers reconnect or reload when it returns, and the host stays signed in. |
| Buzzer emulator stops | It reconnects its buzzers and players get the same ones back. Buzzers already assigned to a game are never given to new visitors. |
| Physical buzzer loses Wi-Fi | It reconnects and receives its current state. Presses made offline are discarded, not sent late. |
| Press arrives late or twice | The game service ignores it, because its round has closed or been claimed. |

**The proof:** an automated test plays a game with emulated buzzers, kills the game service mid-round, restarts it, and checks that the scores and round are intact. It runs on every pull request.

**Limit:** version 1 runs one copy each of Redis and Mosquitto. The game pauses while either restarts, but confirmed scores are kept.

## 7. Security

| Who | How they prove identity | What they can do |
|---|---|---|
| Buzzer, physical or emulated | Its own client certificate | Use only its own MQTT topics, enforced by the broker |
| Service | Its own certificate, checked by both sides | Call only the operations it needs |
| Host | Username and password, exchanged for a short-lived JWT | Control games |
| Online player | Encrypted session cookie from the emulator | Press the one buzzer they were given, which does nothing until the host assigns it |
| Scoreboard viewer | None | View scores only |

### Host login

1. The host signs in through the web app, which passes the credentials to the auth service.
2. The auth service checks the password hash and returns a JWT with a `host` role, signed with its private key.
3. The web app stores the JWT in an encrypted cookie that scripts in the browser cannot read. The encryption keys are kept on persistent storage, so a restart does not sign anyone out.
4. The web app sends the JWT with each host action. The game service verifies it with the auth service's public key.

Version 1 has one host account, configured through a secret.

### Online players

Players need no account. The emulator gives each visitor one buzzer and remembers it in an encrypted cookie. Requests are rate limited, and unassigned buzzers return to the pool when idle, so visitors cannot use up the pool for long.

### Certificates

A private certificate authority (CA) issues the certificates for buzzers and services. Certificates for the emulator's pool are issued in advance, so the emulator never needs access to the CA.

- **Docker Compose:** a one-shot setup container creates the CA if none exists, issues the certificates and exits. Other services start only after it succeeds. Only this container can read the CA's private key.
- **Kubernetes:** cert-manager issues and renews service certificates and stores them as Kubernetes Secrets.

Services read certificate files from a folder in both environments, so their code is the same.

No secrets, private keys or contact details are committed to this repository, and an automated check enforces this.

**Limit:** a physical buzzer's private key is stored unencrypted on the device. Someone who takes a buzzer could impersonate that buzzer, but no other. The host can remove it from the game.

## 8. Networking

Two ports are reachable from outside:

| Port | Used by | Encryption ends at |
|---|---|---|
| 8883 (MQTT over TLS) | Physical buzzers from outside; the emulator and gateway internally | Mosquitto, which must see each buzzer's certificate |
| 443 (HTTPS) | Browsers | Web app in Compose, ingress in Kubernetes |

The emulator has its own web address. In Kubernetes it shares port 443 through the ingress. In Compose, which has no ingress, it uses port 8443.

In Kubernetes, port 8883 uses a TCP load balancer because an HTTP ingress would not pass the buzzer's certificate through to Mosquitto.

- **Finding the broker:** each physical buzzer's configuration holds the broker's address, but the buzzer always checks the certificate against one fixed name, `mqtt.quizbuzzer.internal`. Switching between a laptop and Azure changes one setting and needs no new broker certificate.
- **Wi-Fi:** the Pico 2 W supports 2.4 GHz only. Its Wi-Fi settings live in a file ignored by git, with an example file committed.
- **Clock:** the Pico has no battery-backed clock, so it sets the time over the network at startup before checking certificate dates.
- **Browsers:** locally, the private CA is installed once on the development machine. On Azure, the website uses a public Let's Encrypt certificate.
- **Online demos:** the services run on Azure, and players need only a browser.
- **In-person demos:** the services run on a laptop, joined to the buzzers by a phone hotspot or travel router. This avoids venue Wi-Fi that uses login pages or stops devices reaching each other.

## 9. Running and deploying

| Environment | Purpose | Tools |
|---|---|---|
| Local | Everyday development and demos | Devcontainer, VS Code workspace, Docker Compose |
| Local Kubernetes | Testing the Kubernetes setup | `kind` |
| Azure | Cloud demos, destroyed afterwards to control cost | Terraform, Azure Kubernetes Service |

Because the emulator behaves like real hardware, the whole system can be run and tested without a Pico.

**On every pull request**, GitHub Actions:

1. Builds the services and runs the unit tests.
2. Starts the system in Docker Compose and runs the failure test.
3. Scans for secrets and email addresses.

**Azure deployment** is started manually. GitHub signs in to Azure with short-lived credentials (OpenID Connect), so no cloud password is stored.

## 10. Build plan

Each step ends with something that can be demonstrated.

| Step | Work | Done when |
|---|---|---|
| **1. Core game** | Game service, device gateway, scripted buzzer emulator, certificates, Compose and pull request checks | Emulated buzzers play a full game over encrypted connections |
| **2. Play online** | Auth service, host controls, scoreboard and the emulator's web page | A host and several players complete a game using only browsers |
| **3. Recovery** | Automated failure test | Killing the game service mid-round loses no scores |
| **4. Kubernetes and Azure** | Kubernetes manifests, then Terraform and deployment | One workflow deploys to Azure and another destroys it |
| **5. Real buzzer** | Pico 2 W with a button and LED | A physical buzzer plays against emulated ones |

**Early check, during step 1:** connect one Pico 2 W to Mosquitto using a client certificate and the fixed broker name. This is the least certain part of the design, and the MicroPython MQTT library may need a small change to support it.

## 11. Decisions and trade-offs

| Decision | Alternative | Why |
|---|---|---|
| One MQTT topic per buzzer | One shared topic | The broker can stop one buzzer pretending to be another. A shared topic would not make the order any fairer. |
| Redis decides the winner | Use message order | MQTT does not guarantee order between different senders. An atomic claim always gives exactly one winner. |
| First press to arrive wins | Fairness window | Simpler to build and explain. The design leaves room to add the window. |
| Device gateway separate from web app | One public gateway | Devices and people have different protocols, logins and failure patterns. |
| Standard certificate tools | A custom CA service | Security-critical code is better reused than rewritten. It also avoids Redis needing a certificate from a service that itself needs Redis. |
| Certificates for buzzers, JWT for the host | JWTs for both | A physical buzzer has no keyboard or screen for logging in. |
| Buzzer emulator as a separate service using MQTT | A buzzer page in the web app that calls the game service | Online play exercises the same path as real hardware, and the game needs no special case for it. |
| Save every Redis write to disk | Save once a second | Slower, but the game writes little and must not lose a score. |
| Pico 2 W with MicroPython | ESP32 with C++ and PlatformIO | Simpler tools, no compile step, and millisecond timing is accurate enough. |
| Temporary Azure environment | Always-on hosting | Costs money only during a demo, and proves the environment can be rebuilt from code. |
