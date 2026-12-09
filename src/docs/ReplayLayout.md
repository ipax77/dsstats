The page already has a good amount of useful replay information, but the **Latest Replay should feel like the primary feature of the page**, rather than a section underneath the decoder interface.

I would keep the dark, sci-fi aesthetic and the data density, but restructure the page around three core activities:

- **Replay overview** — quickly understand the outcome of the match.
- **Player comparison** — compare teams, performance and builds.
- **Replay analysis** — navigate breakpoints, charts, units and upgrades.

## **1. What I would change in the current layout**

| Current layout                                           | Proposed improvement                             |
| -------------------------------------------------------- | ------------------------------------------------ |
| Large decoder banner                                     | Compact decoding and folder-management toolbar   |
| Floating Latest Replay heading                           | Integrated replay header with match metadata     |
| Session Progress occupies approximately 20% of the width | Collapsible right sidebar                        |
| Team statistics have equal visual emphasis               | Clearer winner, loser and selected-player states |
| Bright turquoise selected row                            | Subtle tinted background with an accent border   |
| Breakpoint buttons below the statistics                  | Dedicated analysis navigation bar                |
| Detailed background visible throughout                   | Dimmer background behind the working area        |

The biggest opportunity is vertical space. The decoder banner is useful for onboarding, but once a folder is configured, the replay itself should start almost immediately below the navigation.

## **2. Proposed layout**

This is how I would restructure the main replay area, using the data from your screenshot as an example.

mydsstats

Home　 Replays　 Decode　 Profiles　 Config

&#x20;Decode All

Manage folders

● Ready · 1 replay decoded

## **Latest Replay**

1 / 1

# **Standard**

09 Dec 2026 · 17:31 · EU

Team 2 victory

&#x20;12:22

Team 1 · 4.6%

Middle control

90.4% · Team 2

Bunker destroyed at 02:46

Team 1

Defeat

Player

APM

Army

Kills

GrowZZ

11

4.18k

24.29k

MrMoustache

13

4.02k

21.19k

BirnemitBein

5

3.50k

10.28k

Ø

10

3.90k

18.59k

Team 2

Winner

Player

APM

Army

Kills

puppyLisk

54

4.88k

18.04k

PAX

23

4.31k

33.17k

Joker

6

4.07k

18.85k

Ø

28

4.42k

23.35k

Build comparison

Middle chart

Replay details

Breakpoint

12:22 / 12:22

\#2 MrMoustache

Gas 1Upgrades 950

Unit composition

\#5 PAX

Gas 2Upgrades 1.07k

Unit composition

Conceptual wireframe. Commander icons, income, build controls and some secondary actions are omitted from this preview for readability, but should remain in the actual interface. Unit tiles are placeholders.

## **3. Make the replay header more informative**

Currently, the header primarily tells us that the game mode was Standard. I would turn it into a compact match summary that immediately communicates the outcome.

# **Standard**

EU · 09 Dec 2026 · 17:31

## **Team 2 wins**

Your result: Defeat

Match duration

# **12:22**

Bunker down

# **02:46**

Tracked player

### **BirnemitBein**

4.6%

Middle control

90.4%

Team 1

Team 2

The middle-control visualization is particularly useful because it communicates the dominance of one team without having to read two separate badges. The grey portion represents the remaining 5%, whose meaning is not specified in the screenshot.

## **4. Improve the team tables**

I would retain the side-by-side tables. They work well for a 3v3 game and are one of the stronger aspects of the existing design.

However, I would distinguish three different player states visually:

MrMoustache

13 APM

Selected Team 1 player — red accent with a subtle background.

PAX

23 APM

Selected Team 2 player — green accent with a subtle background.

BirnemitBein

5 APM

Tracked profile — separate indicator, independent of build selection.

Additional improvements would be right-aligned numeric columns, consistent column widths across both teams, subtle highlighting of the highest statistic in each column, and matching team colors in the build comparison below.

## **5. Rethink Session Progress**

I wouldn't remove Session Progress, but I would make it expandable and collapsible. It describes the gaming session, whereas Latest Replay describes the individual match.

In its collapsed state, it could look like this:

**Session Progress**

Last 6 hours

Games

# **1**

Playtime

# **12:22**

Win rate

# **0%**

Rating gain

# **0.00**

On larger monitors, the user could pin the existing detailed session sidebar. On smaller monitors, it could be displayed as a compact horizontal summary or opened as a drawer.

## **6. Introduce a dedicated replay timeline**

The current breakpoint buttons are functional, but a timeline would make the application feel much more like a replay analysis tool.

Here is an interactive example using your existing breakpoints:

### **Replay breakpoint**

## **12:22**

5:00

10:00

12:22 (end)

Build comparison at 12:22

Interactive UI concept. In the actual application, switching breakpoints would update the available player statistics, builds and upgrades.

The timeline could eventually contain markers for bunker destruction, gas purchases, upgrades and other significant game events, provided the decoder exposes those data points.

## **7. Recommended page proportions**

Replay workspace: \~80%Sidebar: \~20%

## **8. What I would implement first**

| Priority | Change                                                   | Impact    | Estimated effort |
| -------- | -------------------------------------------------------- | --------- | ---------------- |
| 1        | Collapse the decoder hero banner                         | Very high | Low              |
| 2        | Integrate the Latest Replay heading and match header     | High      | Low              |
| 3        | Refine team colors and player selection                  | High      | Low              |
| 4        | Add the middle-control visualization                     | High      | Low              |
| 5        | Make Session Progress collapsible                        | High      | Medium           |
| 6        | Align build comparison cards with their respective teams | High      | Medium           |
| 7        | Introduce analysis tabs and replay timeline              | High      | Medium           |
| 8        | Make replay navigation sticky when scrolling             | Medium    | Medium           |

Effort estimates are relative, as I haven't inspected the underlying implementation.

**My preferred design direction would be a compact, data-dense game analytics dashboard rather than a conventional website.** I would preserve the yellow accents, red and green team colors, sci-fi background, and existing functionality while establishing a more consistent visual hierarchy.

Ideally, on a 1920 × 1080 monitor, the entire match summary, both team tables, breakpoint controls and at least the beginning of the build comparison should be visible without scrolling.

That changes the design direction slightly. Since you already have a dedicated Middle Control chart, I would retain it rather than replace it with a simplified visualization. The main question is how to integrate it without pushing the player statistics and build comparisons too far down the page.

## **1. Treat the Middle Chart as an expandable analysis section**

I would introduce a compact middle-control indicator in the match header that also acts as the chart toggle. This would replace the standalone "Middle chart" button.

Here is an interactive layout concept:

Latest Replay

REPLAY / EU

# **Standard**

09 Dec 2026 · 17:31 · 12:22

Team 2 — Winner

Bunker down at 02:46

4.6%Middle Control · 7 changes90.4%Click to expand chart

Team 1

Defeat

Player

APM

Army

Kills

GrowZZ

11

4.18k

24.29k

MrMoustache

13

4.02k

21.19k

BirnemitBein

5

3.50k

10.28k

Team 2

Winner

Player

APM

Army

Kills

puppyLisk

54

4.88k

18.04k

PAX

23

4.31k

33.17k

Joker

6

4.07k

18.85k

Breakpoint

5:00

10:00

12:22 (end)

\#2 MrMoustache

Build details

\#5 PAX

Build details

Click the middle-control bar to expand or collapse the chart. The chart trajectory is approximated from your screenshot; secondary table columns are omitted for this preview only.

## **2. Refine the existing chart**

Your existing chart provides useful historical information, and I would preserve all of its functionality, including tier upgrades, refineries and bunker markers.

Visually, I would make the following adjustments:

| Element                    | Proposed change                                 |
| -------------------------- | ----------------------------------------------- |
| Chart height               | Approximately 220–260 px by default             |
| Axis labels                | Muted grey instead of bright yellow             |
| Grid lines                 | Subtle, lower contrast                          |
| Team lines                 | Keep red and green, consistent with team tables |
| Time axis                  | One-minute labels, with exact times on hover    |
| Tier upgrades / Refineries | Move into the chart header                      |
| Bunker marker              | Dashed yellow line with timestamp               |
| Close button               | Replace with integrated collapse chevron        |
| Legend                     | Include final middle-control percentages        |

## **3. Alternative: Give the chart its own analysis workspace**

There are three reasonable ways to position the chart within Latest Replay.

**A. Chart above teams**

Current approach. Best for understanding match progression first.

**B. Chart below teams**

Player statistics remain visible even with the chart expanded.

**C. Tabbed analysis**

Switch between build comparison and middle chart without increasing page height.

## **4. Potentially connect the Middle Chart and breakpoints**

This is where I see the greatest functional potential beyond the visual redesign.

**Middle Control**

Selected breakpoint: 5:00

Synchronized breakpoint

MrMoustache

Build at 5:00

PAX

Build at 5:00

Selecting a breakpoint could highlight the corresponding position on the Middle Control chart. This would make it easier to correlate army compositions, upgrades and economic decisions with the progression of middle control.

It could also work in reverse: clicking a position on the chart selects the nearest available decoded breakpoint. This assumes the existing replay data supports that synchronization.

## **My preferred approach**

I would choose **Option B — chart below the team statistics**, with the compact expandable indicator in the header.

That establishes a logical reading order:

1. Who won the game?
2. How did the individual players perform?
3. How did middle control develop?
4. What builds and upgrades were responsible?

I would also persist the expanded or collapsed chart preference locally, so users who frequently analyze middle control don't need to reopen it for every replay.

This preserves the existing analytical functionality while making Latest Replay considerably more compact and easier to navigate.