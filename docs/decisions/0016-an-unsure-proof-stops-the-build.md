# 0016: A proof that may be empty stops the build

## Decision

Owner, 28 December 2026. Asked about "Silent warning: make `VER106` an error, so maybe-empty proofs stop the build", with the options "Make it an error", "Keep the warning" and "Error with opt-out", the owner picked:

> Make it an error

The question and answer are in the project thread that sorted the findings from building a real app (answers page: https://claude.ai/artifact/XkGgUU9qBhi4iSS743ynAD).

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

A proof that rests on assumptions which can never all hold proves anything, false claims included. When Z3 cannot tell whether they can hold (`VER106`), the proof is not known to mean anything. As a warning, such code built.

## What it rules out

- Building code whose assumptions could not be checked, unless a project weakens the check on purpose. That is already reported by `VER107`.

## What it costs

A project that builds today with a `VER106` warning stops building. It has to simplify the contracts or split the method.

## Status

Built.
