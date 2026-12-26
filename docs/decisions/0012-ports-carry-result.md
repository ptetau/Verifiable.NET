# 0012: An inbound port carries a `Result`

## Decision

Owner's answer of 23 December 2026, recorded on [#363](https://github.com/ptetau/Verifiable.NET/issues/363): an `[InboundPort]` method that takes a `Result` gets a port that carries it. `IsSuccess`, `Value` and `Error` all pass through, and what is inside is checked like any other value. The parameter is not refused.

*Only the section above binds. The rest of this page is an explanation, written by an agent.*

## Why

Today the port accepts such a parameter and loses the value without a message. That is the worst of the possible answers.

It also matters more since [0002](0002-hard-boundary.md). If a port is the way into proved code, a port must be able to carry what proved code takes.

## Example

A method takes `Result<OrderId, string>`. The port reads the outside data, checks that a successful result holds a valid `OrderId`, and passes a failed one on with its message.

## What it rules out

- A port that drops part of its input without a message, for any type. If a port cannot carry a type, the generator must say so.

## What we turned down

- **Refusing a `Result` parameter** with a message. Honest, but it leaves the user without a way in.

## What it costs

More generated code, which needs its own tests ([0009](0009-no-blind-trust.md)).

## Status

Partly built. A port carries a `Result` as `RawResult<TValue, TError>` ([#419](https://github.com/ptetau/Verifiable.NET/issues/419)), and a parameter type that a port sees it cannot carry is `VER210`. Missing: a value that the port does not see being lost is lost without a message ([#363](https://github.com/ptetau/Verifiable.NET/issues/363)). No getter body is read, and an inherited or explicit interface property is not looked at. The cases are listed in the [guide](../guides/inbound-ports.md#supported-wire-types).
