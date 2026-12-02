# Changelog

## [Unreleased]

- Sharpie answers questions in the `#help` forum from the public SharpMUSH docs, with sources, reactions and stickers that show what they are doing, Solved and Get a person buttons, per-member and spend limits, and a 30-day log.
- The bot token and API key are Docker secrets readable only by the container's user; the container runs read-only, without capabilities or privilege escalation.
- Sharpie has a personality file: a smug little anthro cat coder, they/them, with a list of phrases they never use.
- The instructions and a map of every docs page stay in Claude's one-hour prompt cache, renewed while the forum is quiet, and the per-member limits grow when the last week's questions cost less than planned.
