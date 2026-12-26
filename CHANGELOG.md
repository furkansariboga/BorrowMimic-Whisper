# Changelog

## 0.4.0

- The speech recognizer runs inside the game now (whisper.cpp). There is no Python program any more and nothing to unpack.
- The speech model is smaller: a download of 190 MB instead of 490 MB. The files of earlier versions are deleted after that.
- It needs less memory, about 0.4 GB instead of 1 GB.
- A Mac with CrossOver needs no special files any more (not tried on a real Mac yet).

## 0.3.0

- Mimics are rarer. The first level of a run always has one (`FirstLevel`). On later levels the game draws it with the same chance as any other big monster. `LevelChance` is gone.
- The first time a mimic sees two players next to each other, it runs away. After that it also attacks when players are together.
- It comes back with the look and the voice of one of the two it ran from.
- A mimic that a player hits drops its disguise at once. What hits do to real players is unchanged.
- Medium and heavy objects and weapons knock the mimic down for a moment, in disguise and as a monster. Light objects do not.
- Everybody near hears the mimic, also the player whose voice it uses. A microphone that picks it up from the loudspeakers does not add new phrases.
- Fixed: when the game took a transformed monster away, its body, movement and sound stayed behind.
- A mimic whose body hangs on an edge, such as the side of the truck's ramp, hops free instead of walking on the spot.
- Rarely (`TruckChance`, 10 %) a disguised mimic waits at the truck at the end of a level.
- A dead mimic leaves two orbs: that of a medium monster and that of a small one, instead of one big one.
- New settings `SpawnRate` and `MonsterDamage`. The host's values count for the whole room.

## 0.2.0

- First version of BorrowMimic-Whisper. It is BorrowMimic 0.2.0 plus the following.
- The mimic understands what is said to it (Turkish and English) and answers with a phrase whose words fit. It follows simple requests: wait, come, jump, crouch, light off.
- The speech recognizer runs on the host's PC. Its program comes with the mod, the speech model is downloaded in the game, once. Without it the mimic goes by the situation only.
