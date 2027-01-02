<p align="center">
  <img src="docs/icon.png" width="200" alt="Smart Home">
</p>

# Smart Home

A self-hosted smart home server for [MegaD-2561](https://ab-log.ru/smart-house/ethernet/megad-2561) controllers, with a Telegram bot as the
remote control.

One small .NET service on a home machine. It decides what every wall switch does, runs automations and schedules, counts water and
electricity, and tells the owner when something goes wrong. No cloud: the only thing that needs the internet is Telegram.

## Features

**Wall switches**
- A click, a double click and a long press of one button do different things.
- A rule can look at what is on now: turn a group on together, turn off whatever is left, switch in a circle.
- One button controls relays of any controller, not only of its own.

**Telegram bot**
- A menu of rooms with the live state of every device; a press switches it.
- A page with everything that is on right now.
- Dangerous actions ask first: water valves, turning off switches marked as important.
- Only listed users are served. Works through a proxy if needed.

**Automations and schedules**
- "State → conditions → action": a fan follows the light, runs on for a while and turns off by itself.
- Forgotten devices turn off after their own time limit.
- Schedules by time and day of the week in the time zone of the house. From the bot: turn one off, skip it once, shift it, set a vacation.
- A person always wins: switching a device by hand cancels what automations have planned for it. Schedules stay.

**Water leaks**
- The leak protection itself lives in the controller and works without the server and the network.
- The server reports a leak, opens and closes the valves from the bot, and warns when water is opened over a wet sensor.
- Cleaning mode: the sensor of one bathroom is ignored for a limited time, then checked.

**Meters**
- Water: the reading is entered once, then counted by the pulses of the meter. Electricity: readings are entered in the bot.
- Usage by month, a 12-month table; for water also today and yesterday.

**Notifications**
- Five categories: security, system, events, automation, meters. Each can have its own topic in a Telegram group.
- The noisy ones can be made silent or turned off from the bot. Security and system cannot, and are sent again for up to a day if Telegram
  is unavailable.
- Optionally: a controller that stopped answering, every start of the server, also after a crash.

**Router**
- Clients of a Keenetic router and their connection policies, read and changed over local SSH.

Automations, schedules, meters, cleaning, notification categories and the router are turned on one by one in the settings.

## How it works

```mermaid
flowchart LR
    Wall[Wall switches,<br/>sensors, meters] --> M[MegaD controllers]
    M -->|relays| D[Lights, fans, heating, valves]
    M <-->|HTTP| S[Smart Home server]
    S <--> T[Telegram bot]
    S <-->|SSH| R[Router]
    S --- DB[(SQLite)]
```

1. A button is pressed, and the controller calls `GET /megad/{controller}?pt=…`.
2. The server reads the relays, finds the matching rules and sends commands to the controllers.
3. The answer `200` tells the controller to do nothing itself. On `204`, or with no answer, it runs its own scenario.

So when the server is down, the controllers fall back to the basic scenarios stored in them.

## Try it

You need the .NET 11 SDK. No hardware and no Telegram: the repository has an example flat with simulated controllers and a fake bot.

```bash
dotnet run --project src/SmartHome.Host
```

Open <http://localhost:5075/debug/menu> to see the menu of the bot in the browser. Press a wall button:

```bash
curl "http://localhost:5075/megad/1?pt=0&click=1"
```

## Configuration

Everything about a house is in one directory, `configs/`. The [example flat](src/SmartHome.Host/configs) is a good start.

| File | What is in it |
|---|---|
| `devices.json` | controllers, their addresses and what is connected to each port |
| `entities.json` | devices by name, time limits, meters, the menu of the bot |
| `automations.json` | rules of the buttons, automations, schedules, the time zone |
| `settings.json` | what is turned on, the database path, the router, users of the bot, the chat of the notifications |
| `appsettings.json` | secrets only: passwords of the controllers and the router, the bot token, the proxy |
| `texts.json` | optional translation of the bot; English without it |
| `nlog.config` | log files |

The files are read at the start in this order: the house, `settings.json`, `appsettings.json`; a later one overrides an earlier one. Keep
everything but `appsettings.json` in git.

A rule of a button:

```json
{
  "Button": "button.hall",
  "Presses": [ "Press", "Click" ],
  "Actions": [ { "Entity": "light.hall", "Command": "Toggle" } ],
  "Response": "Handled"
}
```

A schedule:

```json
{
  "Id": "floor_heating",
  "Name": "Floor heating",
  "Rules": [
    { "Trigger": { "At": "21:00" }, "Actions": [ { "Entity": "heater.floor", "Command": "On" } ] },
    { "Trigger": { "At": "03:00" }, "Actions": [ { "Entity": "heater.floor", "Command": "Off" } ] }
  ]
}
```

## Running on a server

The server is made for Linux with systemd and the ASP.NET Core 11 runtime.

```bash
dotnet publish src/SmartHome.Host -c Release -r linux-x64 --self-contained false -o publish
```

- The published files have no `configs/` in them, so an update never overwrites the settings of the house. Put your own directory next to
  `SmartHome.Host.dll` and start the server from there (`WorkingDirectory` of the systemd unit).
- The server does not start with a broken configuration. `dotnet SmartHome.Host.dll --check` lists the mistakes without starting anything.
- Set `MegaD:UseSimulator` and `Telegram:UseFakeBot` to `false` or leave them out: `--check` does not accept them in production.
- Keep the database outside the program directory (`Storage:DatabasePath`). It is copied once a day, and before every change of its schema.
- The server listens on port 5075. In every controller, set the server address and the script `megad/{controller id}`. The fallback and leak
  protection scenarios are set up in the controllers too; the server does not write them.
- `/megad` answers only the addresses of the controllers. Do not expose the port to the internet.

## Project layout

| Project | What it does |
|---|---|
| `SmartHome.Core` | devices, state, rules, automations, the menu as data, meters, notifications; knows nothing about hardware or Telegram |
| `SmartHome.Integrations.MegaD` | MegaD-2561 controllers and their simulator |
| `SmartHome.Integrations.Keenetic` | Keenetic router |
| `SmartHome.Clients.Telegram` | the bot and the delivery of notifications |
| `SmartHome.Persistence` | SQLite database and its backups |
| `SmartHome.Host` | the application: composition, endpoints, configuration |
| `tools/SmartHome.ScenarioDoc` | draws diagrams of all rules from the configuration |

Dependencies go one way, to `SmartHome.Core`.

## Tests

```bash
dotnet test SmartHome.slnx
```

Most tests run the whole server against fake controllers and a fake Telegram. Golden files record the answer and the commands for every press
of the example flat. Tests of the author's own home need a private repository and are skipped without it.

## Built with

.NET 11 · ASP.NET Core · EF Core + SQLite · [Telegram.Bot](https://github.com/TelegramBots/Telegram.Bot) ·
[SSH.NET](https://github.com/sshnet/SSH.NET) · [NLog](https://github.com/NLog/NLog) · NUnit
