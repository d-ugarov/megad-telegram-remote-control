
> Generated from the house files, do not edit by hand.

## Buttons

### Hall switch

`button.hall`

```mermaid
flowchart LR
  n1(["click"])
  n2["switch over:<br/>Hall light"]
  n1 --> n2
  n3(["long press"])
  n4["turn off:<br/>Hall light<br/>Kitchen light<br/>Kitchen apron<br/>Bathroom light<br/>Living room chandelier<br/>Living room spots<br/>Bedroom light<br/>Bedroom night light"]
  n3 --> n4
```

### Kitchen switch

`button.kitchen`

```mermaid
flowchart LR
  n1(["click"])
  n2["switch over:<br/>Kitchen light"]
  n1 --> n2
  n3(["double click"])
  n4["switch over:<br/>Kitchen apron"]
  n3 --> n4
```

### Bathroom switch

`button.bathroom`

```mermaid
flowchart LR
  n1(["click"])
  n2["turn on:<br/>Bathroom light<br/>pause 0.1 s<br/>turn on:<br/>Bathroom fan"]
  n3{{"Bathroom light<br/>is off?"}}
  n1 --> n3
  n3 -->|yes| n2
  n4["turn off:<br/>Bathroom light"]
  n3 -->|no| n4
```

### Bedroom switch left

`button.bedroom_left`

```mermaid
flowchart LR
  n1(["click"])
  n2["turn off:<br/>Bedroom light<br/>Bedroom night light"]
  n3{{"Bedroom light<br/>Bedroom night light<br/>some on, some off?"}}
  n1 --> n3
  n3 -->|yes| n2
  n4["switch over:<br/>Bedroom light<br/>Bedroom night light"]
  n3 -->|no| n4
```

### Bedroom switch right

`button.bedroom_right`

```mermaid
flowchart LR
  n1(["click"])
  n2["turn off:<br/>Bedroom light<br/>Bedroom night light"]
  n3{{"Bedroom light<br/>Bedroom night light<br/>any is on?"}}
  n1 --> n3
  n3 -->|yes| n2
  n4["turn on:<br/>Bedroom night light"]
  n3 -->|no| n4
  n5(["long press"])
  n6["switch over:<br/>Bedroom light"]
  n7{{"Bedroom light<br/>Bedroom night light<br/>all in the same state?"}}
  n5 --> n7
  n7 -->|yes| n6
```

### Living room switch

`button.living_room`

```mermaid
flowchart LR
  n1(["click"])
  n2["switch over:<br/>Living room chandelier<br/>Living room spots"]
  n3{{"Living room chandelier<br/>Living room spots<br/>all in the same state?"}}
  n1 --> n3
  n3 -->|yes| n2
  n4["turn off:<br/>Living room chandelier<br/>Living room spots"]
  n3 -->|no| n4
  n5(["double click"])
  n6["switch over:<br/>Living room spots<br/>pause 0.1 s"]
  n5 --> n6
```

### Living room switch 2

`button.living_room_2`

```mermaid
flowchart LR
  n1(["click"])
  n2["turn on:<br/>Living room chandelier<br/>(and the controller runs its own scenario)"]
  n3{{"Living room chandelier<br/>Living room spots<br/>none is on?"}}
  n1 --> n3
  n3 -->|yes| n2
  n4(["long press"])
  n5["switch over:<br/>Floor heating"]
  n4 --> n5
```

## Automations

### Bathroom fan follows the light

`bathroom_fan`

```mermaid
flowchart LR
  n1(["Bathroom light (any): on for 5 min"])
  n2["turn on: Bathroom fan"]
  n3{{"Bathroom fan is off?"}}
  n1 --> n3
  n3 -->|yes| n2
  n4(["Bathroom light (any): off"])
  n5["timer 30 min, then<br/>turn off: Bathroom fan"]
  n6{{"Bathroom fan is on?<br/>it was on for 20 min or less?"}}
  n4 --> n6
  n6 -->|yes| n5
  n7["timer 1 h, then<br/>turn off: Bathroom fan"]
  n8{{"Bathroom fan is on?<br/>it was on for more than 20 min?"}}
  n4 --> n8
  n8 -->|yes| n7
  n9(["Bathroom light (any): on"])
  n10["stop the timer: turn off Bathroom fan"]
  n9 --> n10
```

## Schedules

### Floor heating

`floor_heating`

```mermaid
flowchart LR
  n1(["21:00 every day"])
  n2["turn on: Floor heating"]
  n1 --> n2
  n3(["03:00 every day"])
  n4["turn off: Floor heating"]
  n3 --> n4
  n5(["07:00 Mon, Tue, Wed, Thu, Fri"])
  n6["turn on: Floor heating"]
  n5 --> n6
  n7(["09:00 Sat, Sun"])
  n8["turn on: Floor heating"]
  n7 --> n8
  n9(["11:00 every day"])
  n10["turn off: Floor heating"]
  n9 --> n10
```

## Auto-off

| Left on for | Device |
|---|---|
| 2 h | Bathroom fan |
| 8 h | Hall light, Kitchen light, Kitchen apron, Bathroom light, Bathroom mirror light, Living room chandelier, Living room spots, Bedroom light, Bedroom night light |

## What controls each device

| Device | Buttons | Automations and schedules | Auto-off |
|---|---|---|---|
| Hall light | Hall switch (click, long press) | — | 8 h |
| Kitchen light | Hall switch (long press)<br/>Kitchen switch (click) | — | 8 h |
| Kitchen apron | Hall switch (long press)<br/>Kitchen switch (double click) | — | 8 h |
| Bathroom light | Hall switch (long press)<br/>Bathroom switch (click) | — | 8 h |
| Bathroom mirror light | — | — | 8 h |
| Bathroom fan | Bathroom switch (click) | Bathroom fan follows the light | 2 h |
| Main contactor | — | — | — |
| Living room chandelier | Hall switch (long press)<br/>Living room switch (click)<br/>Living room switch 2 (click) | — | 8 h |
| Living room spots | Hall switch (long press)<br/>Living room switch (click, double click) | — | 8 h |
| Bedroom light | Hall switch (long press)<br/>Bedroom switch left (click)<br/>Bedroom switch right (click, long press) | — | 8 h |
| Bedroom night light | Hall switch (long press)<br/>Bedroom switch left (click)<br/>Bedroom switch right (click) | — | 8 h |
| Floor heating | Living room switch 2 (long press) | Floor heating | — |
