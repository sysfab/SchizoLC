# SchizoLC

Mod that adds schizophrenic effect into the game

The effects run on the local client. Each effect has a configurable enable switch and trigger chance. The percentages below are the default chances before the separate automatic cancellation roll. By default, cancellation starts at 100% on the first moon visit and drops by 20 percentage points per visit, down to 0%. The cancellation chance resets when the Company fires the crew.

Use `/trigger <event name>` after landing to activate an effect manually. The command bypasses the enable switch, chance rolls, and once-per-visit limits. Effects still check for the game state and objects they need.

## Effects

1. Solo
Impact: HIGH
After 10 seconds alone, roll a 2% chance if at least one teammate is alive. On success, hide and mute teammates locally until the moon visit ends or the local player dies. On the ship's map, stationary corpse markers show where teammates or their already-visible bodies were when the effect started. Solo cancels Where when it starts.

2. Lights off
Impact: MEDIUM
Every 60 seconds in the facility, roll a 0.5% chance to turn off the facility's powered lights locally. The effect can trigger automatically once per moon visit and lasts until the visit ends or the local player dies.

3. Monsters
Impact: LOW
Every 60 seconds spent outside or in the ship, roll a 0.5% chance to hear nearby Forest Keeper footsteps or an Eyeless Dog sound.

4. Leaving
Impact: LOW
Every 30 seconds the player stays alone inside the facility, roll a 2% chance to display "Ship autopilot will leave at ..." as if an early departure vote had been cast. Automatic activation requires at least two in-game hours to have passed, no existing departure alert, and a fake departure time earlier than the normal one. The timer resets if the player leaves the facility or a teammate comes within proximity voice range. The effect can trigger automatically once per moon visit.

5. Late
Impact: MEDIUM
At or after 18:00, roll a 1% chance every 30 seconds in the facility. On success, show 23:00 on the local clock, make the moon look dark, and display the vanilla midnight departure warning. Restore the normal clock and lighting when the displayed time reaches midnight. The effect can trigger automatically once per moon visit.

6. Mixup
Impact: LOW
When landing, roll a 5% chance to shuffle the names shown for teammates on the ship's radar monitor. At least two eligible teammate targets are required. The local player's name stays the same.

7. Height
Impact: MEDIUM
When the player attempts a jump toward a potentially lethal drop, roll a 4% chance to intercept the jump. Track the furthest grounded point for up to one second, then simulate the fall in the local view. A lethal simulated fall shows the death screen and then returns the view to the safe position.

8. Mime
Impact: HIGH
When landing, roll a 2% chance to mute the local player's outgoing proximity and walkie-talkie voice until the moon visit ends or the local player dies.

9. Shop
Impact: LOW
Every 30 seconds after landing, before 13:00, roll a 0.5% chance to spawn a fake delivery dropship if no real delivery is queued or underway. The effect can trigger automatically once per moon visit. The fake dropship takes off when the player presses "Retrieve items" or 30 seconds after touchdown, whichever comes first.

10. Voices
Impact: HIGH
Continuously keep up to ten non-silent, one-second voice clips per remote player. When landing, roll a 1% chance to replace audible remote voices with a continuous sequence of randomly selected clips from their respective histories, played in reverse.

11. Empty hands
Impact: LOW
When picking up an item, roll a 3% chance to start a 1–2 second timer. If the item is still held in the same slot and can be hidden safely, play its drop sound and hide it locally for three seconds. Slot switching and dropping are blocked while the item is hidden.

12. Scared
Impact: LOW
While in facility, each 30 seconds roll 0.5% chance. If rolled - play 'fear' animation (sound, screen filter when get instant fear (like teammate dying))

13. Is it me?
Impact: LOW
After the player walks through an open facility doorway, wait one second. If it is still open and no living teammate is within five metres of the doorway, roll a 2% chance to place an empty-handed copy of the player there. It turns to face the viewer and plays a Bracken sound if available. It disappears two seconds after being seen, after eight seconds if unseen, or when the viewer comes within 1.5 metres.

14. I'm almost.. here
Impact: LOW
When the player moves forward toward a visible facility exit and no living enemy is within 7.7 metres, roll a 2% chance. On success, lock the camera on the exit, slow movement before the player reaches it, and gradually tilt the view while increasing the field of view by up to 20 degrees. After two seconds, use the exit to teleport the player if the destination is available. Exits hidden by Mainless are excluded.

15. Poltergeist
Impact: LOW
Every 30 seconds in the facility, roll a 1% chance to animate a door within 15 metres. Toggle the animation and play the associated door sounds up to four times, half a second apart. Stop early if the player comes within interaction range. Restore the original animation state if the real door has stayed in the same state.

16. Where?
Impact: MEDIUM
When a visible teammate moves out of sight, roll a 1% chance to hide their model and name locally and mute their footsteps. Their voice stays audible. After ten seconds, reveal them as soon as they are out of sight. This effect does not run during Solo.

17. Steps
Impact: LOW
Every 30 seconds in the facility, roll a 2% chance to play footsteps along a short path that ends outside the player's view. The ending is a scrap drop sound, silence, a fall-death sound with a fear effect, or a mine explosion sound with a fear effect.

18. Mine
Impact: MEDIUM
When landing on a moon, roll 3% chance. If it hits - while in facility, trigger mine sounds at close positions to the player (5-10 meters), at normal mine interval

19. Is it loot?
Impact: MEDIUM
When landin on a moon, roll 2% chance. If it hits - for all mine that spawn - mute it locally and hide its blinking lights. Its scan marker shows a random scrap item and value. The mine can still detonate.

20. Bullet hell
Impact: HIGH
When landing, roll a 2% chance to hide turrets, their lights, and their scan markers locally. They still make sounds and fire. Also, while in facility, randomly play turret aim sound with 15-25 second delay.

21. Time to sell
Impact: LOW
When the player comes within four metres of the sell bell on Gordion, roll a 5% chance to ring it locally for 4.5 seconds. Move back out to the five-metre reset distance before another approach can trigger a roll.

22. Drowning
Impact: LOW
For every 30 seconds of walking outdoors, roll a 2% chance to play the local drowning sound and sink the camera for up to three seconds.

23. Blood
Impact: LOW
For every 30 seconds of walking in the facility, roll a 1% chance to make living players leave local blood decals as they walk. Players hidden by Solo or Where leave no decals. The effect persists after the local player's death and clears when the ship begins leaving.

24. Teleporting
Impact: LOW
For every 30 seconds of walking in the facility, roll a 1% chance to play a fake beam-up if a standard ship teleporter is available. The local player sees the particles and hears the beam-up sounds without being teleported.

25. Mainless
Impact: HIGH
When landing, roll a 1% chance to hide and barricade both sides of the main entrance locally, disable interaction, and hide its scan marker. The effect persists after the local player's death and ends when the ship begins leaving.

26. Derealization
Impact: MEDIUM
For every 30 seconds on a moon, roll a 1% chance to show 'derealization effect'. Disable sprinting, slowly slowdown player, play oxygen low sound and apply shader that slowly shifts polygons in random directions. Lasts 4 seconds. Ends suddendly with all efects ending immediatly

27. Hit.. who?
Impact: MEDIUM
Every 30 seconds on a moon, roll a 3% chance to hit a teammate within shovel reach if you have a shovel in hand or in an inventory slot and are carrying no two-handed item. Other players see you equip the shovel, turn toward the teammate, and swing. Your own view and selected slot stay unchanged. The hit deals normal shovel damage. Teammates hidden by Solo or Where cannot be targeted.

28. Wrong Side
Impact: LOW
After using a facility exit, with a chance of 2% the local player briefly sees the side they just left. The view snaps to the actual destination as soon as they move or after one second, whichever comes first. The exit works normally and player controls stay responsive. Skip transitions triggered by I'm almost.. here.
