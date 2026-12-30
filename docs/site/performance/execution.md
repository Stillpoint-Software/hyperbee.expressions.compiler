---
layout: default
title: Execution
description: "How fast delegates and closures compiled by Hyperbee.Expressions.Compiler run, compared with Expression.Compile() and FastExpressionCompiler."
parent: Performance
nav_order: 2
---

# Execution Performance

A delegate from HEC takes 0.3-0.5 ns longer to call than one from the System compiler (SEC). Calling it allocates nothing.

Each operation in these tables is a thousand calls, so 1 us in a table is 1 ns per call. A single call of a small delegate is too short to
measure on its own. 20 iterations, 8 warmup. See [how the benchmarks run](../performance.html#how-the-benchmarks-run).

## Calling a delegate

| A thousand calls | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple x1000 | 1.40 us | 1.63 us | **1.86 us** | 33% slower |
| TryCatch x1000 | 1.17 us | 1.62 us | **1.62 us** | 38% slower |
| Switch x1000 | 2.22 us | 2.66 us | **2.48 us** | 12% slower |

The percentages look large because these bodies do almost nothing: a whole call takes 1-3 ns. For a body that does more work, the same fraction of
a nanosecond is a much smaller share.

### When the difference matters

Compiling with HEC saves about 40 us or more per expression in the [compilation benchmarks](compilation.html). At 0.5 ns per call, a delegate has to
be called about 80,000 times before SEC makes up for that.

## Calling a closure

| A thousand calls | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Call the first x1000 | 2.29 us | 3.16 us | **2.54 us** | 11% slower |
| Call the last x1000 | 2.21 us | 3.18 us | **2.55 us** | 16% slower |

The benchmark creates a thousand closures of one lambda, then calls the first or the last of them. They run at the same speed.

## Why delegates are bound to a target

HEC binds every delegate to a target object, even when the body doesn't need one. SEC does the same. A delegate for a static method without a
target needs an extra step on each call, in which the runtime moves every argument over by one place.

This table shows the cost of that step. Both delegates run the same `a + b`, written directly in IL without any of the three compilers:

| Time per call | .NET 10 | .NET 11 |
|:--------------|--------:|--------:|
| Without a target | 2.47 ns | 2.51 ns |
| With a target | **2.08 ns** | **2.00 ns** |

This benchmark has only 3 iterations, so read the difference as roughly half a nanosecond.
See [Delegates and Closures](../overview/delegates.html#the-target) for what the target holds.
