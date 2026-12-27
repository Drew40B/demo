# Quiz Buzzer: design

A live quiz game with physical and emulated buzzers. Each player has either a Raspberry Pi Pico 2 W with a button and an LED, or an **emulated buzzer** in any browser. A host reads out a question and opens the round. The first valid press wins the chance to answer and lights up that player's buzzer.

The game is deliberately simple. The interesting part is what sits behind it: **a service can be stopped in the middle of a game without losing a score.**

> **Status:** design complete, game service complete with its rules, storage and gRPC API. A host can run a game from a browser, and anyone can watch the scores. Next: [phase 7](#11-development-phases), a review of everything so far. A real Pico 2 W still has to connect, to finish phase 4.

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
11. [Development phases](#11-development-phases)
12. [Decisions and trade-offs](#12-decisions-and-trade-offs)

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
6. The host ends the game, which frees its buzzers. The final scores are kept for 24 hours.

A score belongs to a buzzer. The host can assign or remove buzzers only between questions, so nobody can escape a lockout by leaving and rejoining. Removing a buzzer also removes its score.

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

- **By hand, for now:** a simple page has a few buzzers with a button and a light. Anyone who opens it can press any of them, so it is reachable only from the same computer. Phase 8 replaces it with the page described next.
- **In a browser:** a player opens the page and is given a free buzzer from a fixed pool, such as `web-07`. The page shows its ID, a button and a light.
- **In automated tests:** a scripted mode presses buzzers without a browser. Each scripted buzzer presses at a random moment whenever it is open.

## 4. Messages and data

### MQTT topics

| Topic | Direction | Contents |
|---|---|---|
| `buzzers/{id}/press` | Buzzer to gateway | Round ID, reaction time |
| `buzzers/{id}/state` | Gateway to buzzer | Whether the buzzer is assigned to a game, round ID, whether buzzers are open, LED state |
| `buzzers/{id}/status` | Buzzer to gateway | Online or offline |

- Every ID is issued by the server side. A buzzer gets its ID when it is set up, and only repeats the IDs it was given. A press needs no ID, because a buzzer can win a round only once.
- A **round ID** identifies one period when buzzers are open. A question can take several rounds: each wrong answer starts a new round with a new ID, so a late press from the previous round cannot count.
- `state` is a retained message: the broker keeps the latest one and sends it to a buzzer as soon as it reconnects.
- `status` uses MQTT's "last will" feature, so the broker reports a buzzer that disappears. It is also retained, so a gateway that restarts learns which buzzers are online and corrects any state that became old while it was away.
- `press` and `state` are JSON, such as `{"roundId":"…","reactionMs":250}` and `{"assigned":true,"roundId":"…","open":true,"led":false}`. `status` is the plain text `online` or `offline`.
- `open` is specific to each buzzer: it is false for a player who is locked out.
- Buzzers do not know which game they are in, only whether they are assigned. The game service holds that, so moving a buzzer needs no change on the device.

### gRPC

The game service offers three groups of operations, defined in [game.proto](src/QuizBuzzer.Contracts/game.proto):

- **Presses:** submitted by the device gateway.
- **Host actions:** create a game, assign buzzers, remove buzzers, open a round, mark an answer, skip a question and end the game.
- **Live updates:** a stream for the gateway and web app. Each new connection starts with a full snapshot, so a client that reconnects is immediately up to date. The gateway and the web app each follow all games with one stream, however many people are watching. The web app fetches a finished game with a single call.

Updates hold whole games, not differences, so a client only has to keep the latest. They also say whether each buzzer is open, so the gateway does not need to know the rules. A refused host action returns an error that names the rule it broke.

### Redis

Only the game service connects to Redis. It stores games, the current question and round, lockouts, scores and buzzer assignments. Redis publish/subscribe tells every running copy of the game service when something changes. These announcements are not stored, so one can be lost while a connection is down. Each live stream therefore also checks for changes every 5 seconds.

| Key | Holds |
|---|---|
| `games` | IDs of games that have not ended |
| `game:{id}` | Version, question number, round ID, and the winning buzzer and reaction time |
| `game:{id}:players` | Player name for each buzzer |
| `game:{id}:scores` | Score for each buzzer |
| `game:{id}:lockouts` | Buzzers locked out of the current question |
| `buzzer:{id}` | The game a buzzer is assigned to, so it can only be in one |

The game rules are written in C#. A host action loads the game, applies the rules, and saves only if the game's version has not changed. If it has, the action starts again from the new state. Presses are the exception: they are decided inside Redis, as described next.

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

The claim is a single Redis script. It checks that the round ID is current, that the round is unclaimed and that the player is not locked out, then records the winner. Redis runs the script as one indivisible step, so two presses can never both win, even with several copies of the services running. The script also increases the game's version, so a host action being saved at the same moment cannot overwrite the claim.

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
| Press arrives late or twice | The game service ignores it, because its round has closed or been claimed. If the winner's press is sent again, the answer is still "won", in case the first reply was lost. |
| Host clicks twice | Marking and skipping name the round they apply to, so the second click is refused and cannot score twice. |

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
2. The auth service checks the password hash and returns a JWT with a `host` role, signed with its private key. The key is used only for this. The JWT lasts 4 hours unless configured otherwise, and at most a day.
3. The web app stores the JWT in an encrypted cookie that scripts in the browser cannot read. The encryption keys are kept on persistent storage, so a restart does not sign anyone out.
4. The web app sends the JWT with each host action. The game service verifies it with the auth service's public key. It accepts host actions only with both a valid JWT and the web app's certificate.

The web app allows each address ten login attempts a minute.

Version 1 has one host account. A command sets its password and stores only a hash. Docker Compose also has a public default password, which works until another is set, so that the demo starts in one step. For that reason, its web app can be opened only from the same computer unless configured otherwise. A real deployment must not have a default: without one, nobody can sign in until a password is set.

### Online players

Players need no account. The emulator gives each visitor one buzzer and remembers it in an encrypted cookie. Requests are rate limited, and unassigned buzzers return to the pool when idle, so visitors cannot use up the pool for long.

### Certificates

A private certificate authority (CA) issues the certificates for buzzers and services. Certificates for the emulator's pool are issued in advance, so the emulator never needs access to the CA.

- **Docker Compose:** a one-shot setup container creates the CA if none exists, issues the certificates and exits. Other services start only after it succeeds. Only this container can read the CA's private key.
- **Kubernetes:** cert-manager issues and renews service certificates and stores them as Kubernetes Secrets.

Services read certificate files from a folder in both environments, so their code is the same. They read them at startup, so a renewed certificate takes effect after a restart.

One CA issues every certificate, so a valid certificate only proves that its owner belongs to the system. The name in it decides what the owner may do:

- **Mosquitto** uses the name as the username for topic permissions, and as the client ID, so one buzzer cannot disconnect another. Each certificate can have only one connection at a time.
- **Redis** gives access only to the name `game-service`, and only to the game's own keys.
- **The game service** accepts presses only from `device-gateway`, and host actions only from `web-app` with a host's JWT. Both can follow live updates. Only the health check is open to callers without a certificate.

Apart from that default password, no secrets, private keys or contact details are committed to this repository, and an automated check enforces this.

**Limit:** a physical buzzer's private key is stored unencrypted on the device. Someone who takes a buzzer could impersonate that buzzer, but no other. The host can remove it from the game.

## 8. Networking

Two ports are reachable from outside:

| Port | Used by | Encryption ends at |
|---|---|---|
| 8883 (MQTT over TLS) | Physical buzzers from outside; the emulator and gateway internally | Mosquitto, which must see each buzzer's certificate |
| 443 (HTTPS) | Browsers | Web app in Compose, ingress in Kubernetes |

The emulator has its own web address. In Kubernetes it shares port 443 through the ingress. In Compose, which has no ingress, it uses port 8443, and the web app uses 8442.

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

## 11. Development phases

The build plan lists what can be demonstrated. Phases are the smaller pieces of work that lead there, in the order they will be built.

| Phase | Build plan step | Work | Done when | Status |
|---|---|---|---|---|
| **1. Establish foundation** | 1 | .NET solution, game service skeleton with a health check, devcontainer, and pull request checks for the build, tests and secrets | The skeleton builds and its test passes on a pull request | ✅ |
| **2. Game rules and Redis** | 1 | Games, rounds, lockouts, scores and buzzer assignments stored in Redis, with the atomic claim script | Tests against a real Redis play a full game, and simultaneous presses always give exactly one winner | ✅ |
| **3. Game service API** | 1 | gRPC operations for presses and host actions, and the live update stream | A test client plays a full game over gRPC, and a client that reconnects gets a full snapshot | ✅ |
| **4. Certificates and broker** | 1 | Certificate setup container, Mosquitto with per-buzzer topic permissions, encrypted Redis and gRPC connections, Docker Compose, and the early Pico 2 W check | Compose starts with every connection encrypted, the broker refuses a buzzer that uses another's topics, and a Pico connects with its certificate | Pico check left |
| **5. Gateway and scripted buzzers** | 1 | Device gateway, the emulator's scripted mode, and a Compose run on every pull request | Emulated buzzers play a full game from press to LED | ✅ |
| **6. Host and scoreboard** | 2 | Auth service, host login, host controls, public scoreboard, and a simple page for pressing a buzzer by hand | A signed-in host runs a game with scripted buzzers from a browser, and anyone can watch the scores | ✅ |
| **7. Sanity check** | 1–2 | Full review of the architecture and code so far: whether the design still fits, whether the code matches it, and security, failure handling, tests, readability and documentation | Every finding is fixed, or recorded here with the reason for leaving it, and all tests pass | Next |
| **8. Browser buzzers** | 2 | The emulator's web page, buzzer pool, player cookies and rate limits | A host and several players complete a game using only browsers | Planned |
| **9. Recovery test** | 3 | Automated test that kills and restarts the game service mid-round | The test passes on every pull request with scores and round intact | Planned |
| **10. Kubernetes** | 4 | Kubernetes manifests, cert-manager, ingress and the MQTT load balancer, tested on `kind` | A full game runs on a local cluster | Planned |
| **11. Azure** | 4 | Terraform, sign-in from GitHub with short-lived credentials, and deploy and destroy workflows | One workflow deploys to Azure and another destroys it | Planned |
| **12. Real buzzer** | 5 | Pico 2 W firmware, button and LED | A physical buzzer plays against emulated ones | Planned |

## 12. Decisions and trade-offs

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
