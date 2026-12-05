# API v2 Resources — supplied historical snapshot

Source: <https://tmp.talv.space/sc2arcade/api-v2/resources/>

Draft dated 14 November 2026, design revision `fd3f37f`. Supplied as
`Pasted text (2).txt` in the linked ChatGPT conversation and preserved on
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
The contract · working draft · 14 Nov 2026
Resources
Every read in the v2 draft, by family. Each read has a number (L1 lobbies, M1 maps, R1 profiles, G1 matches, D1 ladder, S1 statistics), so feedback can point at it. Paths are relative to /api/v2. Every family ends with what is new compared with v1; its open questions are collected on Open questions.

Contents
01
Lobbies
02
Lobby event feed
03
Maps
04
Profiles
05
Matches
06
Ladder
07
Statistics
08
Sources
Data exists
Lobbies, statistics
Fed by the lobby and outcome streams, which run live today. Statistics are computed from the lobby tables.
Partly
Maps, ladder
Map info and headers are collected; versions, discovery, locales and reviews are planned. The ladder runs as a prototype, CN and EU.
Planned
Profiles, matches
Names come from lobbies already. BattleTags, clans, portraits and game summaries wait on their collectors.
Lobbies
Key: regionId, epoch, id (v1's region, bucket and record: the same numbers).

Field	Notes
status	open while on the list; closed once it has left the list and is not decided yet (at most about 120 s); then started, abandoned or unknown
basis	how status was decided: preview, presence, heuristic, gap
createdAt · closedAt · concludedAt	Battle.net's creation time; last seen on the list; when status was decided
reopened	how often the lobby came back to the list after a conclusion
arcade	arcade or melee
map · extensionMod · multiMod	{ id, version }
variant	{ index, category, mode }; mode as Battle.net sends it
speed · title · host · seats	seats is { taken, capacity }, humans; a player is { handle, name }
observedAt · checkedAt	the last change we saw; the last complete pass that had the lobby
Parts on request (include=): roster (slots with team, kind and player), titles (every title the lobby had), joins (who joined and left, when; privileged for a concluded lobby), mapInfo (map name, icon, category).

#	Read	Returns
L1	GET/lobbies/open?regionId=	every open lobby of the region (or all regions), not paged; one cacheable form with roster and map info
L2	GET/lobbies/open/count	lobbies and players per region, total, observedAt
L3	GET/lobbies/{regionId}/{epoch}/{id}	one lobby, open or concluded; every include
L4	POST/lobbies/batch	up to 100 lobbies by key
L5	GET/maps/{regionId}/{mapId}/lobbies	lobbies that used the map as map or mod, newest first; state=concluded|open|any, status=; paged
L6	GET/profiles/{regionId}/{realmId}/{id}/lobbies	lobbies the player was seen in, newest first; filters as L5; paged
L7	GET/lobbies/concluded?regionId=&after=	concluded lobbies in the order they were concluded: the incremental sync for exports
L1 is a snapshot with one cacheable form. In v1 the open list was 58% of all API requests and 2.8 TiB a year, most of it the site's own lobby page polling every 9 s. An anonymous L1 answer is the same bytes for everyone, cached at the edge for 10 s. A client that wants changes follows the event feed.
Depth depends on the tier (v1: 45 days anonymous, 90 signed in). An older single lobby is a 403; an older page is the end of the list.
L7 can return a key twice when a lobby reopened: a consumer upserts by key.
No region-wide history by creation time: no consumer reads it, and L7 is the better order for a sync.
new in v2 arcade, basis, concludedAt, variant.category, speed, map versions, checkedAt, CN. Dropped: surrogate-id cursors, E(n) result codes, recentlyClosedThreshold, the embedded profile's avatar and last-online time on every slot.

Lobby event feed
For the keyed and partner tiers. Following lobbies as they open, fill and start is what bots, companion apps and community servers asked for most.

Form	Request	For
Stream	GET/events/lobbies?regionId=	Accept: text/event-stream (server-sent events), resumed with Last-Event-ID; browsers, bots that stay connected
Pull	GET/events/lobbies?regionId=&after=	{ items, next }; servers on a timer, serverless code
Removals	GET/events/removals?after=	hidden profiles, private or deleted maps, withdrawn reviews, blanked titles; a consumer that stores data applies them
Both forms deliver the same events with the same ids, and an event's id is its cursor. The token goes in the Authorization header, never in the URL. A browser's EventSource cannot set a header, so a browser reads the stream with fetch. Filters: regionId (required), mapId (up to 20), type, minTaken (only once that many seats are taken), excludeHost (up to 50 handles, so a community can keep a harasser's lobbies out of its channel).

Type	Carries	When
lobby.opened	the lobby	first seen on the list
lobby.changed	changed fields only	a list row changed
lobby.roster	joined, left, seats, the roster	a preview differed from the one before
lobby.closed	closedAt	it left the list; not yet decided
lobby.concluded	the whole lobby with status, basis	decided, at most about 120 s after closing
lobby.match	the lobby's key and its match	a game summary was attributed, minutes to an hour after the start
feed.gap	from, to, reason	the region was not observed in between
Guarantee	Rule
Order	total per region
Delivery	at least once; de-duplicate by id
Retention	24 hours (removals: 90 days); an older cursor is a 410
Start	"now", or ?from=snapshot, which first sends a lobby.opened for every open lobby
Liveness	a comment line every 15 s; feed.gap after 70 s of silence from the source
Limits	2 streams per keyed key, more by a partner's terms
id: 2:000184467
event: lobby.roster
data: {"id":"2:000184467","type":"lobby.roster","at":"2026-11-14T09:15:00.000Z","regionId":2,
data:  "lobby":{"epoch":1731542400,"id":51234},"joined":[{"handle":"2-S2-1-123456","name":"Player#123"}],
data:  "left":[],"seats":{"taken":5,"capacity":6},"roster":{…}}
Illustrative only: the field set is the draft's, but the id format and values are made up. lobby.started is not a type: a start is lobby.concluded with status: started. After a feed.gap, re-read L1 and continue.

Maps
Maps were v1's most complained-about data. v1 learned of a map or a new version only when someone hosted it, so maps stayed "one version behind". v2 separates how a map is found from who hosts it.

Source	Finds	State
A lobby uses the map or mod	that version, at once	built
Discovery past the newest id	maps nobody hosted yet	planned
A periodic re-check of known maps	new versions of maps nobody hosts	planned
A refresh request (M12)	one map, now, on its author's word	new
Keys: a map is (regionId, mapId), a version is (regionId, mapId, major, minor), and files and images are their content hash. A map is always matched by id, never by name. Map fields include type, name, description, author, currentVersion, reviews, popularity, and available (false once Battle.net no longer has it). Strings are plain text, capped at 2,000 characters: a client escapes what it shows.

#	Read	Returns
M1	GET/maps?regionId=&type=&categoryId=&author=&q=&order=	a page of maps; order by published, updated, name, popularity; q matches the whole name and its words
M2	GET/maps/{regionId}/{mapId}	one map; include=variants,locales
M3	POST/maps/batch	maps by key
M4	GET/maps/by-hash/{archiveHash}	the map and version of a file (from a replay or a cache file)
M5	GET/maps/{r}/{id}/versions	every version: number, private, times, hashes
M6	GET/maps/{r}/{id}/versions/{major}.{minor}	one version's header: variants, attributes, screenshots, how-to-play, patch notes, dependencies
M7	GET/maps/{r}/{id}/locales	names and descriptions per locale
M8	GET/maps/{r}/{id}/dependencies	the chain; an uncollected pinned version is collected: false, not an error
M9	GET/maps/{r}/{id}/dependents	maps and mods that depend on this one
M10	GET/maps/{r}/{id}/reviews	reviews with author, rating, text, times
M11	GET/maps/{r}/{id}/players	the map's player base: lobbies joined and started, last played
M12	POST/maps/{r}/{id}/refresh	read the map again now (its author or a partner, at most once an hour)
M13	GET/maps/changes?regionId=&after=	maps and versions in the order we learned of them: sync, and "published lately"
M14	GET/map-categories	the category list
M5, M6 for old versions, M8 and M9 need a sign-in, as in v1. File hashes only where the author's download settings allow.
M11 follows the players' privacy settings (v1 ignored them here).
A deleted map leaves a tombstone, so lobbies that used it still resolve. Its text, images and files are no longer returned.
Cross-region identity (asked for since 2020): the same map has an unrelated id on each region. The draft suggests separate map-groups. A group is suggested when maps share a non-generic image and also a name or an author account, and confirmed by the author or the operator. Only confirmed groups sum statistics. Measured on maps played in Sep 2026, shared images pair maps that carry 55–74% of games started; the file hash pairs only 7%.
new in v2 discovery and re-check, dependents (M9), refresh (M12), changes (M13), collected: false instead of an error, observedAt and checkedAt.

Profiles
Key: (regionId, realmId, id), handle R-S2-realm-id. This is the same record as a ladder character.

Fact	Seen through	So it is
Handle, character name	every lobby the player sits in	current for anyone who plays public lobbies
BattleTag, clan tag, profile link	other sightings of the player online	known only for players seen online
Ladder standing	the ladder section	D9
Portrait	a read per player	current value only; v1's avatar code until then
Fields: name, battleTag, clanTag, profileLink, portrait, lastSeenAt (the last sighting by any source; v1's lastOnlineAt renamed, because it is not proof of being online), private, and observedAt per fact. Parts: ladder, maps, names (earlier names: moderators only).

#	Read	Returns
R1	GET/profiles/{regionId}/{realmId}/{id}	one profile
R2	POST/profiles/batch	profiles by handle
R3	GET/profiles/by-link/{regionId}/{profileLink}	the profile an in-game profile link points to
R4	GET/profiles?regionId=&name= | ?battleTag=	search: a name prefix of at least 3 characters, or an exact BattleTag
R5	POST/profiles/resolve	partner tier: a character name and code resolved to its profile link now, or unresolved
R6	GET/profiles/{…}/maps	the maps the player plays: joined, started, hosted, time waiting, last played
R7	GET/profiles/{…}/reviews	the reviews the player wrote
R8	GET/profiles/changes?regionId=&after=	partner tier: profiles whose name, BattleTag, clan or link changed: the incremental sync
No list without a filter. Nothing enumerates profiles; whole-set consumers use R8 under partner terms.
R5 is SC2 Pulse's request (2026-04, 2026-05). It is rate-limited by the partner's terms.
Unknown parameters and names under 3 characters are a 400 (v1 silently ignored them).
new in v2 clanTag, per-fact observedAt, R2, R5, R8, the ladder part.

Matches
A match is a game summary: Battle.net's own record of a finished game, named by its content hash. It has the map, the mode, the end time and duration, and each player's team, race and result.

v1 asked Blizzard's web API for each player's last 25 games and paired them with lobbies by timestamp. Players who don't share data were missing, the API broke repeatedly from 2024, and an unpaired lobby showed E(255).
A summary is one record for every player of the game, whether they opted in or not.
A match is attributed to a lobby when its human players are the lobby's last roster and it started after the lobby closed. It is never attributed by map name.
Scope (decided): games of public lobbies first. Watching more, most likely every game of a chosen map or mode, is an operator option for later. Reading every active player's history is not built: that is what made v1's match table 1.8 billion rows.
#	Read	Returns
G1	GET/lobbies/{regionId}/{epoch}/{id}/match	the lobby's match, or { state: "pending" | "none" }; also include=match
G2	GET/matches/{hash} · POST/matches/batch	matches by hash
G3	GET/maps/{regionId}/{mapId}/matches	games on the map, newest first
G4	GET/profiles/{…}/matches?from=&to=&mapId=&type=	the player's games; follows the privacy setting
G5	GET/matches?regionId=&after=	matches in the order they were stored: the incremental sync
Fields: hash, map, type (custom, coop, 1v1 … 4v4, ffa), endedAt, durationSeconds, players[] with result (win, loss, tie, undecided, observer), lobby with its attribution method. new in v2 teams, races, duration, the lobby.match event. Dropped: /match/candidates and /matches/:date/participants, which exposed the legacy pairing's guesses.

Ladder
All under /ladder/{regionId}. First consumer: SC2 Pulse, which asked for the current season's ladders and match history, CN first.

In the first version	Later, when asked for	Out
the current season: queues, divisions, standings, boards, tier bounds	earlier seasons; rankings as of a past moment; team standing history	per-game rating change (not in the data)
characters and teams by key, in batches	name search	merging characters into a person
a character's recent games, and the regional game feed	games of other modes as ladder history	BattleTags (profiles are their place)
#	Read	Returns
D1	GET/seasons/current · /seasons/{season}	id, year, number, start and end
D2	GET/queues	the season's queues, with each one's scan state
D3	GET/divisions?queue=&teamType=&league=	divisions with league, tier, ladder id, member count
D4	GET/divisions/{ladderId}	the latest standings snapshot in rank order
D5	GET/boards/{grandmaster|contenders}?queue=	the board's latest snapshot
D6	GET/tier-bounds?queue=&teamType=	rating bounds per league and tier, each with approximate
D7	GET/rankings?queue=&teamType=	teams of the season by rating, best first
D8	GET/teams/{teamId} · POST/teams/batch	a team's current standing and members
D9	GET/characters/{realmId}/{id} · POST/characters/batch	name, teams of the season, activity
D10	GET/characters/{realmId}/{id}/games	stored game summaries, newest first
D11	GET/games?after=	the region's games in the order they were stored; never misses a late one
D12	GET/games/{hash}	one summary
D13	GET/coverage	what the standings cover: completeness, divisions, identities, freshness, backlog
Coverage is measured, not promised. The game client has no call that lists every division, so discovery is a scan. completeness is verified (checked against a second source), unverified or partial.
A snapshot never changes once taken: re-read and unchanged, it keeps observedAt and advances checkedAt. Unknown values are absent, never a sentinel (no 4294967295 ratings). Team ids are decimal strings.
Fields that differ from Blizzard's API: joinRank is the rank at which a team joined its division, not a best rank. previousRank is a server snapshot taken on an unknown event. race is the race picked for the queue. Tier bounds are derived and can be a few points off. Last-played time, ties, streaks and per-character race counts are not available.
Blizzard-shaped view: three reads under /ladder/{regionId}/compat with Blizzard's paths and JSON names (season, league, ladder), for a collector built on Blizzard's API that wants a region it can't reach there. Every answer has X-Observed-At and X-Coverage headers.
Hosting: our instance serves CN first. A partner's instance can speak the same reads; the OpenAPI document and recorded answers define conformance.
Statistics
Computed from the lobby tables as lobbies conclude. Every answer names its definition number; a changed definition gets a new number, never a silent change.

Measure	Definition 1
hosted	lobbies created in the period, any status
started · abandoned · unknown	of those, by final status
startedByBasis	started split by how sure the count is
participants	humans in the last roster of started lobbies, summed
uniquePlayers	distinct players in the joins of started lobbies
medianWaitSeconds · meanWaitSeconds	closed minus created, for started lobbies
startedLegacy	v1's close rule, kept so charts have one series across the cut
#	Read	Returns
S1	GET/stats/regions?period=&from=&to=	one row per date and region
S2	GET/maps/{regionId}/{mapId}/stats	the same measures for one map
S3	GET/maps/{…}/stats?groupBy=variant	split by game variant (by its text: indexes are not stable across versions)
S4	GET/maps/{…}/stats/hours?weeks=	168 rows, one per hour of the week, averaged over 4 to 12 weeks
S5	GET/stats/regions/hours?weeks=	S4 for a whole region
S6	GET/maps/{…}/stats/returning?period=	new and returning players per period, observed through public lobbies
S7	GET/stats/definitions	each measure's text and definition number
Periods are UTC days, weeks (from Monday) and months. A period is complete: false until every lobby created in it has concluded.
Rows, not columns: v1's column arrays per region are a chart's shape, not a contract's.
Not yet: average game length and win rates (they wait on matches). Private and melee play are not observable from public lobbies. Ratings and leaderboards are not ours to compute.
new in v2 per variant, per hour of the week, returning players, median wait, written definitions. CN rows resume when its collector runs; the gap since 2023 stays a gap.

Sources
docs/api-v2/ lobbies.md, events.md, maps.md, profiles.md, matches.md, ladder.md, statistics.md at fd3f37f. Field lists here are shortened; the files have each field's full notes.
← Previous
Access
Next →
Consumers
Working draft of 14 Nov 2026, from the project's design and roadmap documents at commit fd3f37f. Nothing on these pages is built or promised unless it says so; names, numbers and limits can still change. The repository is private for now.
