# Quiz Buzzer: design

A demo application that shows multi-service design, with an emphasis on security and concurrency, through a multiplayer quiz buzzer game.

A host reads out a question and opens the round. The first valid press wins the chance to answer and lights up that player's buzzer. The game is deliberately simple. The interesting part is what sits behind it: every service and buzzer proves its identity with its own certificate, and when several players buzz at once, exactly one wins.

> **Status:** a host can run a game from a browser, each player gets an emulated buzzer on their own device, and anyone can watch the scores. Everything runs in Docker Compose. Anything marked **planned** is designed but not built. See [development phases](#10-development-phases).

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
10. [Development phases](#10-development-phases)
11. [Decisions and trade-offs](#11-decisions-and-trade-offs)
12. [Known limits](#12-known-limits)

## 1. Goals

- Never give a round more than one winner, however many players press at once.
- Encrypt all network traffic between the parts, and verify the identity of every device and service.
- Give each service one clear responsibility.
- Run the same services on a laptop and, later, in the cloud.
- Let anyone try the game without hardware.

| Technology | Role |
|---|---|
| C# / .NET | All services and the web app |
| MQTT (Mosquitto) | Messages to and from buzzers |
| gRPC | Calls between services |
| Redis | Game state and scores |
| Docker Compose | Running everything on one computer |
| GitHub Actions | Tests and checks |
| MicroPython | Buzzer firmware. Planned, apart from a connection check |
| Kubernetes, Terraform | Cloud deployment on Azure. Planned |

**Purposely out of scope:** high availability and automated recovery, to keep the demo simple. [Handling failures](#6-handling-failures) says what happens instead.

**Not in version 1:** player accounts, a question bank, native phone apps and game history.

## 2. Gameplay

1. The host creates a game and assigns buzzers to it, giving each a player name. Several games can run at once.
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
    Buzzer["Physical buzzers<br/>Pico 2 W, planned"]
    Player["Browser<br/>player"]
    Browser["Browser<br/>host and scoreboard"]
    Emulator["Buzzer emulator"]
    Broker["Mosquitto<br/>MQTT broker"]
    Gateway["Device gateway"]
    Web["Web app"]
    Auth["Auth service"]
    Game["Game service"]
    Redis[("Redis")]

    Buzzer <-.->|MQTT over TLS| Broker
    Player <-->|HTTPS| Emulator
    Emulator <-->|MQTT over TLS| Broker
    Broker <-->|MQTT over TLS| Gateway
    Browser <-->|HTTPS| Web
    Gateway <-->|gRPC| Game
    Web <-->|gRPC| Game
    Web -->|gRPC| Auth
    Game <-->|TLS| Redis
```

| Service | Owns | Leaves to others |
|---|---|---|
| **Device gateway** | Translating between MQTT and gRPC | Rules and scores |
| **Game service** | Games, rounds, rules, scores and buzzer assignments | MQTT |
| **Web app** | Host controls and public scoreboard (Blazor Server) | Deciding the rules, and storing data |
| **Buzzer emulator** | Buzzers that run in a browser (Blazor Server) | Games, rules and every other service |
| **Auth service** | Host login and issuing tokens | Games and buzzers |

Mosquitto and Redis are used as supplied, with configuration only.

### Buzzer emulator

The emulator stands in for hardware. Each emulated buzzer has its own MQTT connection, client certificate and topics, as a Pico will have. The rest of the system does not treat it differently, and the emulator has no other route to the game.

- **By players:** each player opens a page and is given a free buzzer of their own, with a button and a light, from a fixed pool. See [online players](#online-players).
- **By script:** each scripted buzzer presses at a random moment whenever it is open. Demos and automated tests use these.

## 4. Messages and data

### MQTT topics

| Topic | Direction | Contents |
|---|---|---|
| `buzzers/{id}/press` | Buzzer to gateway | Round ID, reaction time |
| `buzzers/{id}/state` | Gateway to buzzer | Whether the buzzer is assigned to a game, round ID, whether it is open, LED state |
| `buzzers/{id}/status` | Buzzer to gateway | Online or offline |

- Every ID is issued by the server side. A buzzer gets its ID when it is set up, and only repeats the IDs it was given. A press needs no ID, because a buzzer can win a round only once.
- A **round ID** identifies one period when buzzers are open. A question can take several rounds: each wrong answer starts a new round with a new ID, so a late press from the previous round cannot count.
- `state` is a retained message: the broker keeps the latest one and sends it to a buzzer as soon as it reconnects.
- `status` uses MQTT's "last will" feature, so the broker reports a buzzer that disappears. It is also retained, so a gateway that restarts learns which buzzers are online and repeats the state of each one.
- `press` and `state` are JSON, such as `{"roundId":"…","reactionMs":250}` and `{"assigned":true,"roundId":"…","open":true,"led":false}`. `status` is the plain text `online` or `offline`.
- `open` is specific to each buzzer: it is false for a player who is locked out.
- Buzzers do not know which game they are in, only whether they are assigned. The game service holds that, so moving a buzzer needs no change on the device.

### gRPC

The game service offers four groups of operations, defined in [game.proto](src/QuizBuzzer.Contracts/game.proto):

- **Presses:** submitted by the device gateway.
- **Buzzer status:** reported by the device gateway, so that the host can see which buzzers are offline.
- **Host actions:** create a game, assign buzzers, remove buzzers, open a round, mark an answer, skip a question and end the game.
- **Live updates:** a stream for the gateway and web app. Each new connection starts with a full snapshot, so a client that reconnects is immediately up to date. The gateway and the web app each follow all games with one stream, however many people are watching. The web app fetches a finished game with a single call.

Updates hold whole games, not differences, so a client only has to keep the latest. They also say whether each buzzer is open, so the gateway does not need to know the rules. A refused host action returns an error that names the rule it broke.

### Redis

Only the game service connects to Redis. It stores games, the current question and round, lockouts, scores and buzzer assignments. Redis publish/subscribe tells every running copy of the game service when something changes. These announcements are not stored, so one can be lost while a connection is down. Each live stream therefore also checks for changes every 5 seconds.

| Key | Holds |
|---|---|
| `games` | IDs of games that have not ended |
| `game:{id}` | Version, question number, round ID, the winning buzzer and reaction time, and whether the game has ended |
| `game:{id}:players` | Player name for each buzzer |
| `game:{id}:scores` | Score for each buzzer |
| `game:{id}:lockouts` | Buzzers locked out of the current question, or of the latest one between questions |
| `buzzer:{id}` | The game a buzzer is assigned to, so it can only be in one |
| `online-buzzers` | IDs of the buzzers that are connected |

The game rules are written in C#. A host action loads the game, applies the rules, and saves only if the game's version has not changed. If it has, the action starts again from the new state. Presses are the exception: they are decided inside Redis, as described next. A buzzer's status is also saved by a script, and counts as a change to its game, so that everyone following the game sees it.

## 5. Choosing a winner

```mermaid
sequenceDiagram
    participant B as Buzzer
    participant M as Mosquitto
    participant D as Device gateway
    participant G as Game service
    participant R as Redis
    participant W as Web app
    B->>M: press
    M->>D: press
    D->>G: SubmitPress
    G->>R: Find the buzzer's game
    R-->>G: Game ID
    G->>R: Claim round (atomic)
    R-->>G: Won
    G-->>D: Won (only logged)
    Note over B,W: Everyone learns the result from the live updates
    R-)G: Game changed (publish/subscribe)
    G->>R: Load game
    par
        G-)D: Game with its winner
        D->>M: state (LED on)
        M->>B: state (LED on)
    and
        G-)W: Game with its winner
    end
```

The reply to a press only says what happened to it. The light comes from the live updates instead, so the losers' buzzers also learn that the round has closed.

The claim is [a single Redis script](src/QuizBuzzer.Game/Presses/ClaimRound.lua). It checks that the round ID is current, that the buzzer is still in the game, that the round is unclaimed and that the player is not locked out. Then it records the winner. Redis runs the script as one indivisible step, so two presses can never both win, even with several copies of the services running. The script also increases the game's version, so a host action being saved at the same moment cannot overwrite the claim.

### Known limitation: first to arrive, not first to press

Version 1 picks the first press to *reach* Redis. A player on a slow connection could press first and still lose.

A later version could add a **fairness window**: after the first press, wait about 100 ms, then choose the shortest reaction time among the presses received. Each buzzer measures its own reaction time from the moment it learns that the round is open, so the devices do not need synchronised clocks.

| | First to arrive | Fairness window |
|---|---|---|
| Result | Immediate | Delayed by about 100 ms |
| Effect of a slow connection when pressing | Can change the winner | Removed, if the press arrives within the window |
| Trust | Relies on the server only | Relies on times reported by devices and browsers |

Version 1 prepares for this in two ways: every press already includes a reaction time, which is logged, and stored for the winner, but not used to choose one, and winner selection sits behind one interface in the game service.

## 6. Handling failures

High availability and automated recovery are purposely out of scope. There is one copy of each service, and the game pauses while any that it needs is down. Game state is saved in Redis, so a restarted service can continue a game, but no automated test covers a restart in the middle of one.

| Failure | What the design does |
|---|---|
| Any service stops | Docker Compose restarts it if it fails. The others reconnect by themselves. |
| Emulator restarts | It keeps nothing on disk about who has which buzzer. Players get their own back from their cookie, and a buzzer that is in a game is not given to anyone new. |
| A buzzer disappears | The broker reports it, and the host sees "offline" beside the player. The same is shown for an ID that does not exist. |
| A faulty buzzer never stops pressing | The gateway lets each buzzer have only three presses on their way at once, and ignores the rest, so the others are not held up. |
| Game service or gateway restarts | They keep nothing that matters in memory. The game service reads Redis, and the gateway gets a full snapshot and publishes each buzzer's state again. |
| Redis restarts | It reloads from disk. Every change is written there before it is confirmed (`appendfsync always`). |
| A press arrives late or twice | It is ignored, because its round has closed or been claimed. If the winner's press is sent again, the answer is still "won", in case the first reply was lost. |
| A press is made while disconnected | It is dropped, not sent late. The player can press again. |
| The host clicks twice | Marking and skipping name the round they apply to, so the second click is refused and cannot score twice. |

## 7. Security

| Who | How they prove identity | What they can do |
|---|---|---|
| Buzzer | Its own client certificate | Use only its own MQTT topics, enforced by the broker |
| Service | Its own certificate, checked by both sides | Use only what its role allows, as listed under [certificates](#certificates) |
| Host | Username and password, exchanged for a short-lived JWT | Control games |
| Online player | An encrypted cookie, given with the buzzer | Press their own emulated buzzer |
| Scoreboard viewer | None | View scores only |

### Host login

1. The host signs in through the web app, which passes the credentials to the auth service.
2. The auth service checks the password hash and returns a JWT with a `host` role, signed with its private key. The key is used only for this. The JWT lasts 4 hours unless configured otherwise, and at most a day.
3. The web app stores the JWT in an encrypted cookie that scripts in the browser cannot read. The encryption keys are kept on persistent storage, so a restart does not sign anyone out.
4. The web app sends the JWT with each host action. The game service verifies it with the auth service's public key. It accepts host actions only with both a valid JWT and the web app's certificate.

The web app allows each address ten login attempts a minute.

Version 1 has one host account. A command sets its password and stores only a hash. Docker Compose also has a public default password, which works until another is set, so that the demo starts in one step. For that reason, its web app can be opened only from the same computer unless configured otherwise. A real deployment must not have a default: without one, nobody can sign in until a password is set.

### Online players

Players need no account. The emulator gives each browser one buzzer from a pool of 15, and remembers it in an encrypted cookie that scripts cannot read. The page takes the buzzer only from this cookie, so a player cannot press someone else's.

These rules stop visitors from using up the pool for long:

- A buzzer in a game always stays with its player.
- Any other goes back to the pool 5 minutes after its page was closed, or after 30 minutes even if the page is open.
- A player who returns later gets the same buzzer, if nobody else has it and it is not in a game by then. Otherwise they get another.
- A new player never gets a buzzer that is already in a game, because that place belongs to someone else.
- Each address can ask for a buzzer 30 times a minute. This is enough for a room full of players who share one address.

The game service also checks the format of buzzer IDs and the length of names, instead of relying on the web page.

### Certificates

A private certificate authority (CA) issues the certificates for buzzers and services. Those for emulated buzzers are issued in advance, so the emulator never needs access to the CA.

- **Docker Compose:** a one-shot setup container creates the CA if none exists, issues the certificates and exits. Other services start only after it succeeds. Only this container, and the command that issues a physical buzzer's certificate, can read the CA's private key.
- **Kubernetes (planned):** cert-manager will issue and renew service certificates and store them as Kubernetes Secrets.

Services read certificate files from a folder, which works the same way in both. They read them at startup, so a renewed certificate takes effect after a restart.

One CA issues every certificate, so a valid certificate only proves that its owner belongs to the system. The name in it decides what the owner may do:

- **Mosquitto** uses the name as the username for topic permissions, and as the client ID, so one buzzer cannot disconnect another. Each certificate can have only one connection at a time.
- **Redis** gives access only to the name `game-service`, and only to the game's own keys.
- **The game service** accepts presses and buzzer status only from `device-gateway`, and host actions only from `web-app` with a host's JWT. Both can follow live updates. Only the health check is open to callers without a certificate.
- **The auth service** accepts logins only from `web-app`.

Apart from that default password, no secrets or private keys are committed to this repository. Every pull request is scanned for secrets and email addresses, and cannot be merged if the scan finds any.

**Limit:** a physical buzzer's private key will be stored unencrypted on the device. Someone who takes a buzzer could impersonate that buzzer, but no other. The host can remove it from the game.

## 8. Networking

> The Kubernetes, Azure and Pico parts of sections 8 and 9 are planned.

| Used by | Docker Compose | Kubernetes (planned) | Encryption ends at |
|---|---|---|---|
| Physical buzzers (MQTT over TLS) | 8883 | 8883, through a TCP load balancer | Mosquitto, which must see each buzzer's certificate |
| Host and scoreboard (HTTPS) | 8442, only from the same computer by default | 443, through an ingress | Web app, or the ingress in Kubernetes |
| Emulated buzzers' page (HTTPS) | 8443, only from the same computer by default | 443, at its own web address | Emulator, or the ingress in Kubernetes |

An HTTP ingress would not pass a buzzer's certificate through to Mosquitto, so port 8883 needs its own load balancer.

- **Browsers:** locally, they warn about the private CA. On `localhost` it is fine to continue, and a script can make the browser trust the CA instead. On Azure, the website will use a public Let's Encrypt certificate.
- **Finding the broker:** each physical buzzer's configuration holds the broker's address, but the buzzer always checks the certificate against one fixed name, `mqtt.quizbuzzer.internal`. Switching between a laptop and Azure will change one setting and need no new broker certificate.
- **Wi-Fi:** the Pico 2 W supports 2.4 GHz only. Its Wi-Fi settings live in a file ignored by git, with an example file committed.
- **Clock:** the Pico has no battery-backed clock, so it sets the time over the network at startup before checking certificate dates.
- **In-person demos:** the services will run on a laptop, joined to the buzzers by a phone hotspot or travel router. This avoids venue Wi-Fi that uses login pages or stops devices reaching each other.

## 9. Running and deploying

| Environment | Purpose | Tools |
|---|---|---|
| Local | Everyday development and demos | Dev container, VS Code workspace, Docker Compose |
| Local Kubernetes (planned) | Testing the Kubernetes setup | `kind` |
| Azure (planned) | Cloud demos, destroyed afterwards to control cost | Terraform, Azure Kubernetes Service |

**On every pull request**, GitHub Actions runs three checks, and all must pass before merging:

1. Builds the services, checks the formatting and runs the unit and API tests.
2. Runs [check.sh](scripts/check.sh). It starts the system in Docker Compose, checks encryption and permissions, and plays full games with emulated buzzers and in a browser.
3. Scans for secrets and email addresses.

**Azure deployment (planned)** will be started manually. GitHub will sign in to Azure with short-lived credentials (OpenID Connect), so no cloud password is stored.

## 10. Development phases

Each phase ends with something that can be demonstrated.

| Phase | Work | Done when | Status |
|---|---|---|---|
| **1. Establish foundation** | .NET solution, game service skeleton, dev container and pull request checks | The skeleton builds and its test passes on a pull request | ✅ |
| **2. Game rules and Redis** | Games, rounds, lockouts, scores and buzzer assignments, with the atomic claim script | Simultaneous presses always give exactly one winner, tested against a real Redis | ✅ |
| **3. Game service API** | gRPC operations and the live update stream | A test client plays a full game, and one that reconnects gets a full snapshot | ✅ |
| **4. Certificates and broker** | Certificate setup, Mosquitto with permissions for each buzzer, encrypted connections and Docker Compose | The broker refuses a buzzer that uses another's topics, and a Pico connects with its certificate | Pico check left |
| **5. Gateway and scripted buzzers** | Device gateway, scripted buzzers, and a Compose run on every pull request | Emulated buzzers play a full game from press to LED | ✅ |
| **6. Host and scoreboard** | Auth service, host controls, scoreboard, and a page for pressing a buzzer by hand | A signed-in host runs a game from a browser, and anyone can watch the scores | ✅ |
| **7. Review** | Eleven reviews of the design, code, tests and documentation | Every finding is fixed, or recorded here with the reason for leaving it | ✅ |
| **8. Browser buzzers** | Buzzer pool, player cookies and rate limits | A host and several players complete a game, each on their own device | Check on real devices left |
| **9. Recovery test** | | | Out of scope, to keep the demo simple |
| **10. Kubernetes** | Manifests, cert-manager, ingress and the MQTT load balancer, tested on `kind` | A full game runs on a local cluster | Planned |
| **11. Azure** | Terraform, sign-in from GitHub, and deploy and destroy workflows | One workflow deploys to Azure and another destroys it | Planned |
| **12. Real buzzer** | Pico 2 W firmware, button and LED | A physical buzzer plays against emulated ones | Planned |

**Early check, left from phase 4:** connecting a real Pico 2 W to Mosquitto with its own certificate is the least certain part of the design. The [connection check](firmware/README.md) passes in MicroPython on Linux, but has not been run on a Pico yet.

**Left from phase 8:** the automated test plays a game with a separate browser session for each player, but on one computer. It has not been tried with real phones yet.

**Found in the review, and left for a later phase:**

| Work | Phase |
|---|---|
| Count login attempts, and requests for a buzzer, correctly behind a proxy | 10 |
| Limit how much of the server public visitors can use | 11, before going public |
| Replace the default login | 11, before going public |

## 11. Decisions and trade-offs

| Decision | Alternative | Why |
|---|---|---|
| gRPC between services | REST with JSON, plus WebSockets or server-sent events for live updates | One strongly typed contract covers both ordinary calls and live streams, and generates the client and server code. Each client keeps a connection open and sends many calls and streams over it at once, so a burst of presses needs no new connections or handshakes. The cost is that messages are harder to read and test by hand. |
| MQTT for the buzzers | WebSockets, or calling an HTTPS API directly | It is a common protocol for IoT devices and microcontrollers, which is what a physical buzzer is. The broker also resends the latest state to a buzzer that reconnects, and reports one that disappears. The cost is a broker to run and a gateway to translate to gRPC. |
| Redis as the only store | PostgreSQL, alone or alongside Redis | It is easy to deploy and does two jobs: a fast key-value store for game state, and events that tell each copy of the game service what changed. The data is small and short-lived, so a relational database would add little. The cost is that game history or reports would need another store. |
| Presses are decided by a script inside Redis | The load, change and save route that host actions use | A press must be checked and claimed as one atomic step, and many can arrive at once. A script does this without retries. Host actions are rare, so their rules stay in C#, where they are easier to read and test. The cost is that a few rules, such as the lockout check, also live in the script. |
| Separate auth service | Login inside the web app | Keeps login, the password hash and the token signing key apart from application logic. The public web app never holds the key, so it cannot create tokens. Other services only verify them. The cost is one more service to run for a single login call. |
| Blazor Server for the web pages | React, or Blazor WebAssembly | The UI is not the focus of this project, so one language across the whole system mattered more than the choice of framework. The cost is that every open page holds a connection and memory on the server, which would limit a very large audience. |
| One MQTT topic per buzzer | One shared topic | The broker can stop one buzzer pretending to be another. A shared topic would not make the order any fairer. |
| Redis decides the winner | Use message order | MQTT does not guarantee order between different senders. An atomic claim always gives exactly one winner. |
| First press to arrive wins | Fairness window | Simpler to build and explain. The design leaves room to add the window. |
| Device gateway separate from web app | One public gateway | Devices and people have different protocols, logins and failure patterns. |
| Standard certificate tools | A custom CA service | Security-critical code is better reused than rewritten. It also avoids Redis needing a certificate from a service that itself needs Redis. |
| Certificates for buzzers, JWT for the host | JWTs for both | A physical buzzer has no keyboard or screen for logging in. |
| Buzzer emulator as a separate service using MQTT | A buzzer page in the web app that calls the game service | Online play exercises the same path as real hardware, and the game needs no special case for it. |
| Save every Redis write to disk | Save once a second | Slower, but the game writes little and must not lose a score. |
| Pico 2 W with MicroPython | ESP32 with C++ and PlatformIO | Simpler tools, no compile step, and millisecond timing is accurate enough. |
| Temporary Azure environment | Always-on hosting | Planned. Costs money only during a demo, and shows that the environment can be rebuilt from code. |

## 12. Known limits

These are accepted for a demo:

- **Outages:** after a long one, pages can take around 25 seconds to catch up. During one, a game page opened for the first time can say that a game does not exist, and a buzzer page does not show that its connection is lost.
- **Copies:** each service runs as a single copy. The game service is written and tested to run as several, but not the others.
- **Unfinished games:** a game that nobody ends never expires, and keeps its buzzers.
- **Buzzers without a player:** the emulator keeps its whole pool connected, so the host sees "offline" only for an ID that is not connected, not for a pool buzzer that nobody has taken.
- **Old cookies:** just after the emulator restarts, someone whose cookie is less than 12 hours old could get back a buzzer that has since gone to another player, if they open the page first.
- **Logins:** signing out does not cancel a copied login, which works until it expires.
- **Stolen buzzers:** a certificate cannot be cancelled, so the host has to remove that buzzer from the game.
