# Changelog

## [Unreleased]

- Sharpie's answers no longer carry a sticker. Hand-overs and limit messages still do, and the reactions on the question are unchanged.
- A release announcement of more than 10 messages is posted in the channel all at once. Sharpie used to stop for an hour after every 10 messages, because Discord publishes no more than that to following servers in an hour; now only the publishing waits.
- With `Sharpie__ReleaseRoleId` set, the first message of each release announcement pings that role. The later messages ping nobody.
- A GitHub, Docker Hub, Discord or Claude request that times out no longer stops Sharpie looking for releases, keeping the cache warm, refreshing the docs index or posting the weekly notes; it is logged and tried again at the next look. A question whose answer times out gets Sharpie's "can't think straight" reply, and a Helper in the forum, instead of no reply at all.
- With `Sharpie__ReleaseChannelId` set, Sharpie announces each SharpMUSH release once its Docker images are out: the version, the number of entries under each changelog heading and the release link, then the release's whole changelog section, as consecutive messages in the channel, split to fit Discord and published to following servers in an announcement channel as fast as Discord allows. Prereleases and plugin or template releases are not announced, and the first look posts no past release.
- Sharpie reads the SharpMUSH changelog from its page on sharpmush.com, so they can say what a release changed and which version brought a feature, and that what sits under Unreleased is in no release yet. Each section under a version is named for it, as "[1.0.3] - 2026-11-18 › Added", and a heading that comes again on a page links to its own place (`#added-1`), as GitHub and the docs site number them.
- A mention of Sharpie outside the help forum is answered in that channel, with their take on its recent talk, instead of opening a post. Only `/ask` opens a post.
- The per-member limits are 20 questions an hour and 100 a day, up from 5 and 20.
- `@help <topic>` in any channel, or `/help`, answers there with the in-game help entry and a **Here:** line on how it applies to the channel's recent talk.
- Helpers can save a message as a Helper note (Apps › Save as Sharpie note). Sharpie searches notes beside the docs and cites them; `/sharpie-notes` lists or retires them, and the list can be posted weekly to fold into the docs.
- Sharpie remembers short facts a member states about their own game, uses them only for that member, and drops them after 30 days; `/forget-me` clears them.
- A kaomoji's backticks are escaped before posting, so ``(・`ω´・)`` no longer opens inline code, and none of Sharpie's example kaomoji has one.
- Sharpie's answers, edits and hand-overs carry no link previews, so the Sources line no longer adds a card for every address.
- Asked to correct their answer, Sharpie edits it in place, keeping its buttons, and posts a new reply that links to it and says what changed. An answer split over several messages gets the correction as a new answer instead.
- Sharpie is told how Discord formats a message: softcode always goes in code, an attribute tree inline is wrapped in double backticks, and characters meant literally are escaped. A reply that leaves a backtick outside code, such as ``DATA`42`TO`` written as plain text, is sent back for one rewrite.
- Sharpie answers questions in the `#sharpie-help` forum from the public SharpMUSH docs, with sources, reactions and stickers that show what they are doing, Solved and Get a person buttons, per-member and spend limits, and a 30-day log.
- The bot token and API key are Docker secrets readable only by the container's user; the container runs read-only, without capabilities or privilege escalation.
- Sharpie has a personality file: a cheeky coder, they/them, who jokes less the longer the topic gets, with no cat mannerisms and a list of phrases they never use.
- Sharpie doesn't talk about their own reading or certainty, or use signposts and staged contrasts.
- Each reply is checked for the wording in Wikipedia's "Signs of AI writing" and Sharpie's own list; a reply that uses any is sent back once to be rewritten.
- The README opens with Sharpie's smug portrait and a table of their moods.
- Every request carries the whole softcode guide in the cached prefix, so softcode answers follow it without searching for it.
- The startup log names the stickers Sharpie found. A sticker may name the mood first, as in `Sleepy Sharpie`.
- The instructions and a map of every docs page stay in Claude's one-hour prompt cache, renewed while the forum is quiet, and the per-member limits grow when the last week's questions cost less than planned.
