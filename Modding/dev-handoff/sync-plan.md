# Online sync plan: lag, landing shake, damage feedback

Status: proposal (2026-12-10). Nothing here is implemented yet except where marked.

## What causes the lag today

The client's own character is not predicted. Every button press goes to the host,
the host moves that player, and the client only sees the result when the host's
state comes back.

| Source | Cost |
|---|---|
| Client input sampling (per frame) | 0–16 ms |
| Network, client → host | RTT/2 |
| Host applies input | 8–16 ms |
| Host broadcast at 30 Hz (scaled time) | 0–33 ms, avg 16 |
| Network, host → client | RTT/2 |
| Puppet smoothing `Lerp(dt*20)` | ~50 ms trailing |
| Camera follow smoothing | unmeasured |

Total: about **RTT + 90–130 ms** before your own character reacts. With a typical
Steam relay RTT of 30–80 ms, that is 120–210 ms.

Other problems in the same path:
- No velocity is sent, so nothing can be extrapolated.
- No jitter buffer: 33 ms snapshots through an exponential filter give uneven motion.
- The player-state stream ignores its sequence number, so late packets move puppets backwards.
- The broadcast timer and the smoothing use scaled time, so hit-stop and pauses freeze them.

## Why rollback is not an option

Rollback needs a deterministic simulation that can be saved and re-run. Blasphemous
runs on Unity 2017 with Rewired input, PlayMaker FSMs, behaviour-tree AI and
`Time.deltaTime` physics. None of that is deterministic or snapshottable. Rollback
would mean rewriting the game's simulation.

## Proposed fix

### Phase 1: the client's own character (biggest win)

**Client-authoritative movement, validated by the host.** The client already runs a
full local Penitent (hidden today). Make it the real one:

1. Show the client's local Penitent and make it the camera target. Stop snapping it
   onto its puppet. Hide the client's own puppet instead.
2. The client sends its position, velocity, facing, animation state and action flags
   at 30–60 Hz with a sequence number (new packet `ClientOwnState`).
3. The host moves that player's Penitent to the reported state instead of simulating
   it from input. The host still owns damage, death, enemies and the world.
4. Host validation: if the reported position is impossible (too far from the last one,
   inside a wall, during a cutscene or knockback), the host sends a correction and the
   client blends to it over ~100 ms.
5. Hits on the client's player are applied by the host and sent as events, so the
   client plays hurt/knockback on its own Penitent.

Result: your own movement responds with zero network delay. This is how most
co-op games without determinism handle it.

Risk: cheating is possible (a modified client can move anywhere). For a co-op mod
between friends this is acceptable.

### Phase 2: other players and enemies

**Snapshot interpolation buffer.**
1. Add velocity to the player and enemy state packets.
2. Keep the last 3 snapshots per puppet. Render 100 ms in the past, interpolating
   between the two snapshots around that time. If a packet is late, extrapolate with
   velocity for up to 150 ms.
3. Drop out-of-order player packets with the sequence number (enemies already do).
4. Use unscaled time for the broadcast timer and the interpolation clock.
5. Optionally raise the player broadcast to 60 Hz (small packets).

Result: smooth, evenly paced movement for everyone else, with a fixed ~100 ms delay
instead of jittery lag.

### Phase 3: feedback events

A reliable `HitEvent` packet {target id or slot, type, direction, HP} for things too
short to survive a 20–30 Hz snapshot: hit flash, hurt animation, knockback, parry
clash, guard, heal and prayer effects. The client plays the same visual-only effects
the host does. (In progress as part of this build: hit flash and hurt for enemies
and players.)

## Fake hard-landing shake

Cause: the client's hidden Penitent is moved by setting its position while its own
physics keeps accumulating falling speed. When the snap puts it on the ground, the
game sees a high falling speed and plays the hard-landing shake.

Fix in this build: on the online client, skip the game's "fell from high" check for
the hidden Penitent. Phase 1 removes the root cause, because the local Penitent will
move with its own physics again.

## Order of work

1. Phase 3 hit events and the landing fix (this build).
2. Phase 2 interpolation buffer (low risk, smooths everything).
3. Phase 1 client-authoritative movement (largest change, largest win).
