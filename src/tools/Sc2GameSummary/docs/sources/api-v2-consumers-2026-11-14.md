# API v2 Consumers — supplied historical snapshot

Source: <https://tmp.talv.space/sc2arcade/api-v2/consumers/>

Draft dated 14 November 2026, design revision `fd3f37f`. Supplied as
`Pasted text.txt` in the linked ChatGPT conversation and preserved on
3 December 2026. Original plain-text layout follows. This is historical design,
not the current deployed OpenAPI contract; see [API_ACCESS.md](../API_ACCESS.md).

---

SC2ARCADE API V2
01
Overview
02
Access
03
Resources
04
Consumers
05
Roadmap
06
Technical
07
Open
Who it is for · working draft · 14 Nov 2026
For consumers
Who v2 is for, and the evidence behind its shape. It draws on a year of v1's access logs, what consumers asked for in the project's Discord servers and in conversations from 2018 to 2026, and the site's own frontend. Needs are stated in our words with a date; the conversations themselves are not reproduced.

Contents
01
Who, and what they need
02
How v1 was used
03
Where lobbies fail
04
What consumers told us not to do
05
Asked for, never delivered
06
SC2 Pulse: its collector against v2
07
What a partner agrees to
08
v1 to v2
09
Sources
Who, and what they need
Consumer	Needs	In v2	Tier
The site's frontend	everything it shows today; the open list every 10 s and a lobby every 7.5 s	every resource; the event feed replaces both polls	internal
SC2 Pulse · partner	CN ranked ladder: the current season's snapshots and match history (2026-11); a character resolved to its in-game profile link (2026-04, 05); a reliable source to pull from; a summary on its side with a link back	ladder D1–D13 and the compatible view; profile link resolution (R5); cross-origin reads by terms	partner
epicgui.com · partner candidate; other lobby trackers (starmods.space)	joins, leaves, "full" and "started" as they happen (2026-11); a win/loss tally per map and player; a player's match history	event feed; matches and statistics	keyed; partner for bulk
Community bots and servers (one map, one region)	lobby opened, joins and leaves, started or abandoned, for their map (2026-09)	event feed with mapId	keyed
Rating projects (dsstats)	every lobby of a map with roster and result, incrementally; approved by the map's author	L5, L7; matches	keyed
Map makers	popularity over time; old versions of their own maps; dependencies; search with sorting and genre; fresh map data	maps and statistics	anonymous, keyed
CN community tools	CN lobbies for a site and a chat bot (asked for since 2020)	every lobby read with regionId=5	keyed
Bulk users (exports, research)	whole data sets without hammering the API (2022, 2025)	L7, D11; periodic dumps are an operations question	partner
How v1 was used
From a year of the API's access logs, Nov 2025 to Nov 2026: 69 million requests, with the site down for parts of that year.

58%
the open-lobby list. The lobby page left open in a browser tab is 45% of all requests, from about 4 thousand addresses.

21%
one crawler behind a proxy pool, in two waves. Worth nothing to anyone.

4%
signed-in requests, from 473 tokens.

< 1%
named integrations, from about 120 addresses.

Use	Share of requests	Who
The open-lobby list	58%	about 16 thousand addresses; mostly one tab in the daytime
Profiles (page, summary, matches, most played, reviews)	16%	mostly crawlers; many addresses, one or two requests each
One lobby	14%	mostly crawlers
Maps (page, details, versions, dependencies, reviews, players, stats)	8%	the same
Lobby history	1.6%	about 100 thousand addresses; the heaviest answers (53 GiB)
By kind of client: people on the site 52%; the proxy-pool crawler 21%; scripts and HTTP libraries 12%; search and preview bots 8%; named integrations under 1%.

What it says: the product people use is finding a game now. Third-party integrations are few and small in volume; crawling is large and worth nothing. So v2 serves the open list from the edge, gives integrations the event feed, and asks crawlers for a key.

Where lobbies fail
One week, 7–13 Sep 2026, US, EU and KR: 177,760 lobbies, 83% started and 16% abandoned. Maps grouped per region by games started a day.

Maps	Count	Share of games started	Lobbies abandoned
Busy (over 30 a day), median wait under 2 minutes	18	51%	7%
Busy, 2 to 10 minutes	52	32%	19%
Regular (3 to 30 a day)	285	12%	18% to 42%, rising with the wait
Rare (under 3 a day)	1,974	5%	24% to 49%
Hosted, never started that week	517	0	all
A started lobby's median wait is 130 s on US, 90 s on EU and 79 s on KR; the slowest tenth wait over 7 to 9 minutes.
18 maps are half of all play and fill within a minute: a list is enough for them. The next 52 lose a fifth of their lobbies, so an alert there needs a filter (seat count, host), or it is a hundred messages a day.
The other ~2,800 maps are where lobbies die waiting, and where an alert per lobby is a few a day or fewer. That is where an alert could turn an abandoned lobby into a game. These numbers don't show why a lobby was abandoned, or that an alert would have saved it.
Battle.net has no supported link that joins a lobby from outside the client, so an alert can say "a game is forming", not "click to join".
What consumers told us not to do
Concern	Raised by	In v2
Tools that show who is online or queueing can ruin high-level queues	SC2 Pulse (2026-05)	no online or queue state, ever
Tracking old names is invasive	SC2 Pulse (2026-05); map makers asked for it (2024)	collected, shown to moderators only
Mirroring every profile from the first to the last	the operator (2026-04)	no list that enumerates profiles; batch reads by key; keyed tiers
The live list as a traffic magnet	the operator (2026-11)	a cached snapshot for anonymous clients, the feed for keyed ones
No project should look second class; common data is not "owned"	SC2 Pulse (2026-11)	one contract and one set of tiers for every partner; terms are published
Too many collectors may draw Blizzard's attention	several (2026-10, 11)	one source that others read, which is the case for an API at all
A map author wants their map or reviews hidden	map authors (2024)	privacy settings apply to every tier; the removals feed
Asked for, never delivered
From the project's support channels, 2018 to 2026, and where v2 answers each.

Asked for	When	In v2
Fresh map data: new maps and versions appear late, stale dependencies; a "refresh this map" request	the most repeated complaint, 2020–2025	discovery independent of hosting; observedAt; M12 refresh
Statistics per game variant; per hour of day	2020–2025	S3, S4
A map's retention and average game length	2022, 2023	S6; game length with matches
What depends on this mod	2023	M9
Search by full name, by genre, with sorting; sort open lobbies by fill or age	2020–2026	M1; the open list carries seats and createdAt
An event when a lobby starts or a match ends	2021, 2025, 2026	lobby.concluded, lobby.match
A ping when a lobby is nearly full	2022	minTaken
Keep one host's lobbies out of a community's feed	2025	excludeHost
A player's profile id from a BattleTag or an in-game link	2023, 2024	R3, R4; R5 for partners
Whether a lobby that shows "started" really started	2022	status with its basis
Results missing or E(255) after Blizzard's API changes	2024, 2025	matches from game summaries
Ratings and leaderboards per map	often; declined each time	still not ours to compute; L7 and the matches feed are what rating projects need
Data dumps	2021, 2022, 2025	the sync reads for partners
Clear download rules; a "never downloadable" choice	2021	the privacy settings table
Hiding a profile or BattleTag, and knowing what the setting does	2020, 2022, 2023	the privacy settings table
A legend for result marks; how statistics are computed	at least five times	enumerations documented; statistics carry their definition
A status page and outage notices	2020 on	operations; checkedAt and feed.gap tell a client
CN	since 2020	every read with regionId=5
Declined before and still out: private lobbies (not observable), replays, chat logs, alternate-account detection.

SC2 Pulse: its collector against v2
It reads from Blizzard	Here
the current season	D1, or the compatible view
a league's divisions and tier bounds	D3, D6, or the compatible view
a division's teams and members	D4, or the compatible view
the Grandmaster board	D5
a profile's ladder summary and ladders	D9
a profile's recent matches	D10 (richer: opponents, duration, race; no rating change)
profile metadata (BattleTag, clan)	profiles; not from the ladder data
not in Blizzard's API: a character's in-game profile link	R5, partner tier
Cannot be served: last-played time, ties, streaks, per-character race counts, per-game rating change.

What a partner agrees to
The Third-Party API Policy applies; a partner's written terms add these.

Term	Content
Republishing	which resources it may serve through its own API
Attribution	a link back to sc2arcade.com where the data is shown
Privacy	it applies the removals feed, and respects hidden profiles as the site does
Limits	its rate limit, number of streams, cross-origin access for its site
Reciprocity	what it offers in return, if anything open
v1 to v2
The main v1 routes and where they go. Each resource family on Resources lists what is new and what is dropped.

v1	v2
/lobbies/active (+ includeMapInfo, includeSlots…)	L1 with include=roster,mapInfo
/lobbies/active/count	L2
/lobbies/:r/:bucket/:record	L3 with include=
/lobbies/history by map · by profileHandle	L5 · L6 (separate reads; v1 ignored profileHandle when regionId was given)
/lobbies/…/match	G1
/maps, /maps?archiveHash=, /maps/:r/:id	M1, M4, M2
…/details · versions · dependencies · locales · reviews · player-base	M6 · M5 · M8 · M7 · M10 · M11
/maps/…/match-history	G3
/map-categories	M14
/profiles search · /profiles/:r/:realm/:id · /profiles/:r/:profileGameId	R4 · R1 · R3
…/most-played · map-reviews · matches	R6 · R7 · G4
/stats/regions · /maps/…/stats	S1 · S2
/dimg/:name, sitemap	the site's own, not the contract
/lobbies/…/match/candidates, /profiles/…/matches/:date/participants	dropped: they exposed the legacy pairing's guesses
The frontend moves to v2 in its own repository. dsstats, the chat-bot plugin and other v1 callers move when they choose, and are told before v1 is retired.
v1's saved answers are the coverage reference, and the parity check for migrated rows.
Sources
docs/api-v2/consumers.md §1 to §6, and the coverage sections of each resource file, at fd3f37f.
Usage: sc2arcade.com API access logs and Cloudflare analytics, 3 Nov 2025 to 2 Nov 2026. Lobby figures: the legacy database, read-only.
← Previous
Resources
Next →
Roadmap
Working draft of 14 Nov 2026, from the project's design and roadmap documents at commit fd3f37f. Nothing on these pages is built or promised unless it says so; names, numbers and limits can still change. The repository is private for now.
