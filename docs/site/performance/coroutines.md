---
layout: default
title: Coroutines
description: "Run time, compile time and allocation of BlockAsync and BlockEnumerable with Hyperbee.Expressions.Compiler, Expression.Compile() and FastExpressionCompiler."
parent: Performance
nav_order: 3
---

# Coroutine Performance

[`BlockAsync` and `BlockEnumerable`](../coroutines.html) put `await` and `yield return` in an expression tree. All three compilers support them,
and each compiles the body of the block as well as the lambda around it.

## Execution

Time per call. 20 iterations, 8 warmup.

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync`, suspends 16 times | 5.27 us | 5.64 us | **5.28 us** | same |
| `BlockAsync` | 486.4 ns | 34.4 ns | **31.9 ns** | 15.2x as fast |
| `BlockAsync`, captures | 490.8 ns | 74.8 ns | **35.4 ns** | 13.9x as fast |
| `BlockEnumerable` | 481.0 ns | 23.1 ns | **20.7 ns** | 23.2x as fast |
| `BlockEnumerable`, captures | 480.6 ns | 62.7 ns | **24.8 ns** | 19.4x as fast |

### Blocks that don't suspend

HEC runs these 14-23x as fast as SEC. An async block doesn't suspend when every task that it awaits is already complete, such as a cache hit.

### Blocks that suspend

When a block has to wait, most of the time goes to scheduling the rest of it. The compiler has little effect on that, so all three take about
the same time.

### Blocks that capture a variable

A captured variable adds about 4 ns with HEC. The variable moves into an object that the state machine holds, so the body is still compiled only
once.

## Compilation

One compile per iteration, 25 iterations, 5 warmup. Each compile gets a new tree, because a block keeps the state machine that it builds the
first time.

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync` | 1,062.27 us | 616.87 us | **667.41 us** | 59% faster |
| `BlockAsync`, captures | 1,092.37 us | 644.04 us | **807.10 us** | 35% faster |
| `BlockEnumerable` | 765.40 us | 446.14 us | **356.95 us** | 2.1x as fast |
| `BlockEnumerable`, captures | 817.79 us | 460.27 us | **423.33 us** | 93% faster |
| Nested closure | 94.94 us | 19.16 us | **27.37 us** | 3.5x as fast |

Most of this time goes to `TypeBuilder.CreateType()`, which creates the type of the state machine. That is why a block takes hundreds of
microseconds with any compiler. The nested closure has no block, and is here to compare with. These times vary more between runs than those in
the other tables.

### Allocation

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync` | 84,008 B | 59,928 B | **85,312 B** | 2% more |
| `BlockAsync`, captures | 84,816 B | 64,744 B | **109,704 B** | 29% more |
| `BlockEnumerable` | 49,416 B | 35,688 B | **43,608 B** | 12% less |
| `BlockEnumerable`, captures | 50,736 B | 36,216 B | **47,648 B** | 6% less |
| Nested closure | 7,432 B | 1,112 B | **2,672 B** | 64% less |

An async block that captures a variable allocates the most with HEC, because it moves the variable into an object.

## Where the body goes

The code of a state machine is in a method named `MoveNext`. HEC writes the body of the block directly into that method. SEC can't write into a
`MethodBuilder`, so its state machine holds the body as a delegate in a field, and calls it from `MoveNext`.

HEC can do both, which shows the difference:

| `MoveNext` | Execution | Compile time | Allocated by compiling |
|---|---:|---:|---:|
| `BlockAsync`, written into the type | 31.9 ns | 667.41 us | 85,312 B |
| `BlockAsync`, delegate in a field | 38.9 ns | 747.75 us | 81,752 B |
| `BlockEnumerable`, written into the type | 20.7 ns | 356.95 us | 43,608 B |
| `BlockEnumerable`, delegate in a field | 19.8 ns | 537.47 us | 45,832 B |

### When HEC uses a delegate

- **The body uses a non-public member.** A method in a type can't reach it, and a delegate can.
- **You ask for it.** Set `EmitMoveNextIntoType` to `false` in the `ExpressionRuntimeOptions` of the block.
