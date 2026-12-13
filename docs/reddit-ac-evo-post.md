**Title:**

Used AI to build an open-source practice tool with active reset for AC EVO (as far as I know the first one)

**Body:**

I think one of the main things keeping me off AC EVO for practice is not having resets - having to drive a whole lap just to try one corner again
Ended up going down a massive rabbit hole and adding it to a tool I'd already built for LMU. As far as I know nobody has done active reset in EVO yet. It has among other things:

1. Active reset: set a point anywhere on track and jump back to it with a key or wheel button. Can reset while in motion (keeps the speed you had at the point) or standing, and can repair body damage on reset. It freezes EVO for a split second and puts every part of the car (body, wheels, fuel tank) back. This only works offline - it writes to EVO's memory, so use at your own risk
2. An overlay which puts another telemetry underneath/shaded - you can set the reference; I usually use my best lap
3. Some crude coaching / tips - TBH I usually ignore this unless I get really fed up - sometimes gives helpful tips but only if you have good underlying "better driver" telemetry (instead of just my own)
4. Audio and visual cues on throttle/brake markers
5. Audio and visual feedback after you finish a corner if you mess it up
6. Sector times and lap delta
7. Ability to turn any of the above on/off for races/practice/qualy: don't want to get nagged during a race. Or switch it off for EVO completely

It's got a bunch of other stuff / support for iRacing / LMU / AMS2 / AC just because I play all of these at various times and didn't feel like having separate apps. Feel free to fork / copy only the relevant part for your game. The LMU reset is effectively copied from Inactive Reset by kyraws
To do:

* Reset doesn't put back gear, revs, tyres or fuel yet, and the lap after a reset can be timed oddly
* Customize sectors - ideally want a UI around it
* Adding other overlays so I don't need to open multiple apps
* Figuring out how to add other peoples telemetry instead of just my own bad habits

Please ignore my input overlap...
It's called GhostCoach - don't know why. Claude named it and I was too lazy to change
[Github Repo](https://github.com/willzpop/ghostcoach) - there's a ready-built exe under Releases
