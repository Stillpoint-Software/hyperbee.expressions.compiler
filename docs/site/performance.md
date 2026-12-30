---
layout: default
title: Performance
description: "Benchmarks of Hyperbee.Expressions.Compiler against Expression.Compile() and FastExpressionCompiler: compile time, execution time, and allocation."
nav_order: 5
---

# Performance

`Hyperbee.Expressions.Compiler` is benchmarked against the System expression compiler (SEC) and
[FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) (FEC).

**Run provenance.** Every table on this page comes from `BenchmarkDotNet 0.15.8` on an Intel Core
i9-9980HK, on **.NET 11**, against `FastExpressionCompiler 6.0.0`. Each benchmark class has its own
iteration counts, so they are named per section.

`--` means that the compiler gives a wrong answer for that expression. FEC gives each closure its own copy of a
variable, so two closures that share one don't see each other's changes.

Before a run, the benchmarks check the answer of every compiler for every expression. They also check
that a compiler marked `--` still gets it wrong.

Absolute times drift between machines and between runs. Compare ratios within a table rather than
absolute times across tables. All tiers in a table come from one run.

> Two notes on method, both from mistakes worth keeping in view.
>
> The `Closure` tier once built `Add( parameter, Constant( capturedValue ) )`, which every compiler
> folds into the instruction stream. It measured a constant add, not a closure, so the closure path
> went unmeasured in both the benchmarks and the docs. It then became a lambda that is called in place,
> which needs no closure either. That tier is now named `Invoked`, and `Closure` returns the lambda.
>
> Execution was measured one call at a time, at three iterations. A body like `a + b` runs in less
> time than the harness spends reaching it, so those tiers reported a couple of nanoseconds with
> error bars several times their means, and this page drew a conclusion they could not support --
> see [Execution Speed](#execution-speed). Execution is now measured over a thousand calls per
> operation, which lifts the body above that floor.

---

## Compilation Speed

20 iterations, 8 warmup. Per `Compile` call.

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple | 42.80 us | 2.55 us | **2.88 us** | 14.9x as fast |
| Invoked | 44.13 us | 2.50 us | **3.69 us** | 12.0x as fast |
| Closure | 205.55 us | 7.35 us | **10.09 us** | 20.4x as fast |
| Shared closure | 317.90 us | -- | **16.76 us** | 19.0x as fast |
| TryCatch | 48.02 us | 3.14 us | **4.68 us** | 10.3x as fast |
| Complex | 167.24 us | 2.90 us | **3.61 us** | 46.3x as fast |
| Loop | 87.07 us | 3.67 us | **5.38 us** | 16.2x as fast |
| Switch | 73.62 us | 3.06 us | **4.43 us** | 16.6x as fast |
| Large | 4,552.87 us | 319.00 us | **147.41 us** | 30.9x as fast |

HEC compiles **10-46x as fast** as the System compiler.

**HEC and FEC are 0.3-2.7 us apart on the small expressions, with FEC ahead.** FEC walks the
expression tree and emits IL. HEC lowers to an IR, runs three passes over it, and then emits.

**HEC compiles the large expression 2.2x as fast as FEC.** It has 200 conditions.

### What FEC does not support

To see what FEC 6.0.0 doesn't support, we ran the tests that this project adapted from .NET's own compiler with FEC
in its place, with its fallback to the System compiler turned off. This was on .NET 11, and the run continued after each crash, so
every test has a result. HEC passes 24,061 and skips the 29 that don't apply to it. With FEC:

| Result | Tests |
|---|---:|
| Passed | 19,200 |
| FEC refused the expression | 1,575 |
| FEC made invalid IL, which throws when it is called | 433 |
| Other failures, such as a wrong answer or a missing exception | 1,234 |
| Ended or hung the process | 1,619 |

Many of these share a cause, because one test often repeats an expression over many types. With the fallback on, which
is FEC's default, 20,714 pass. Examples:

- **Refused:** exception filters, and arithmetic on `decimal?`.
- **Invalid IL:** a collection initializer whose `Add` returns a value, and a rethrow inside a nested `try`.
- **Wrong answer:** `<` on `uint` and `ulong`, `ConvertChecked` from `ulong` to `long` (no overflow exception), and two
  closures that change the same variable.
- **Crash:** `OnesComplement` on `int?`.

---

## Memory Allocations (per Compile call)

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple | 4,335 B | 912 B | **1,910 B** | 56% less |
| Invoked | 5,624 B | 903 B | **2,615 B** | 54% less |
| Closure | 8,703 B | 3,068 B | **9,008 B** | 4% more |
| Shared closure | 13,167 B | -- | **16,200 B** | 23% more |
| TryCatch | 5,853 B | 1,526 B | **4,152 B** | 29% less |
| Complex | 4,749 B | 1,398 B | **2,447 B** | 48% less |
| Loop | 6,678 B | 1,118 B | **3,942 B** | 41% less |
| Switch | 6,264 B | 1,311 B | **3,896 B** | 38% less |
| Large | 149,889 B | 29,838 B | **114,672 B** | 23% less |

HEC allocates less than the System compiler, except for an expression that makes closures.

---

## Closures

Making a thousand closures, and calling one a thousand times.

| A thousand times | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Create x1000 | 377.86 us | 27.04 us | **54.56 us** | 6.9x as fast |
| Create shared pair x1000 | 748.57 us | -- | **116.71 us** | 6.4x as fast |
| Call the first x1000 | 2.29 us | 3.16 us | **2.54 us** | 11% slower |
| Call the last x1000 | 2.21 us | 3.18 us | **2.55 us** | 16% slower |

The runtime makes one delegate for each lambda, and each closure is a copy of it with variables of its own.
So every closure of a lambda has the same `Method`, and is called as fast as the first.

---

## Execution Speed

Delegates compiled by HEC, SEC and FEC execute at equivalent speed. Nothing allocates per call.
20 iterations, 8 warmup, a thousand calls per operation.

| A thousand calls | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| Simple x1000 | 1.40 us | 1.63 us | **1.86 us** | 33% slower |
| TryCatch x1000 | 1.17 us | 1.62 us | **1.62 us** | 38% slower |
| Switch x1000 | 2.22 us | 2.66 us | **2.48 us** | 12% slower |

The difference against SEC is a fraction of a nanosecond per call. It does not grow with the body, so it
is the cost of reaching the delegate rather than of the code inside it. FEC has the same cost. The
percentage depends on how much loop and dispatch time is in all three numbers, so read the difference
in nanoseconds.

Only three tiers are measured here. The `Complex` and `Loop` tiers an earlier version of this page
listed came from `ExecutionBenchmarks`, which measures one call per operation at ShortRun settings
and returns confidence intervals wider than its means. Those numbers could not support a conclusion
in either direction, so they are not reproduced.

### This was not always true

The page said the same thing before, but the thing it described was twice as bad. It read the
per-call tiers, all under two nanoseconds with error bars several times their means, as "roughly
equivalent". What those tiers were hiding was a **two nanosecond** gap, not a fractional one: HEC
was **1.75-1.92x** the System compiler per call on small bodies.

The conclusion was close to right for the wrong reason, drawn from measurements that could not
support it either way. It is kept here because the difference between a claim that holds and a
claim that happens to land is the measurement behind it.

The cause was the shape of the delegate rather than the code in it. HEC bound nothing to the
delegate unless the body needed a constants array, so most compiled delegates were open static
ones. `Delegate.Invoke` passes a target in the first slot, and a delegate over a static method with
nothing bound has no target to put there, so the runtime inserts a thunk that shifts every argument
down one on the way through.

**That thunk is still there on .NET 11.** Measured on its own, same `a + b` body, no compiler
involved, a thousand calls per operation:

| Delegate shape | .NET 10 | .NET 11 |
|----------------|--------:|--------:|
| Open static delegate | 2.468 ns | 2.510 ns |
| Closed over a leading argument | **2.075 ns** | **2.002 ns** |

So the fix described below is still load-bearing. Every compiled delegate is now closed over its
constants array, empty when there is nothing to read, which is the shape the System compiler uses
and why its IL for a two-parameter lambda reads `ldarg.1 / ldarg.2`. The emitted IL was never the
problem: for `Simple` and `Switch` it is identical in shape to SEC's, and for `Simple` two bytes
shorter.

---

## Invoked lambdas

`Expression.Invoke( lambda, args )` -- a lambda invoked in place rather than passed around -- is
inlined at the call site. The body runs in the calling frame with its parameters bound as block
variables, which removes a second compilation and removes the capture: an enclosing variable the
body reads becomes an ordinary local read, so nothing is boxed and nothing is allocated per call.
The System compiler does the same.

A lambda used as a *value*, assigned to a variable or field rather than invoked in place, still has
to be made each time, in any compiler. HEC makes one 6-7x as fast as SEC. See [Closures](#closures).

---

## When to Use HEC

| Scenario | Recommendation |
|----------|---------------|
| `BlockAsync` or `BlockEnumerable` | HEC -- the fastest to run, unless the body mostly waits |
| Hot compilation path (many lambdas compiled at runtime) | HEC -- 10-46x as fast as SEC |
| Memory-constrained environment | FEC, or HEC for less than SEC without closures |
| All expression patterns including those FEC doesn't support | HEC |
| Writing to a `MethodBuilder` (`CompileToMethod`) | HEC. FEC's `CompileFastToIL` declines lambdas inside the expression |
| Fastest compilation of small expressions, and fewest allocations | FEC |
| Maximum compatibility, no extra dependency | SEC (`lambda.Compile()`) |

HEC and FEC are both many times as fast as SEC. FEC is slightly faster on small expressions and allocates less.
HEC is faster on large expressions and on running coroutines, and it handles the patterns that FEC does not support.

---

## Coroutine bodies

`BlockAsync` and `BlockEnumerable` are async/await and yield-return expression tree nodes from
[Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions), a separate
package. All three compilers support them. Each compiles the body of the block as well as the lambda
around it. Earlier versions of this page said that FEC does not support them, which was wrong.

Execution, per call. 20 iterations, 8 warmup.

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync`, suspends 16 times | 5.27 us | 5.64 us | **5.28 us** | same |
| `BlockAsync` | 486.4 ns | 34.4 ns | **31.9 ns** | 15.2x as fast |
| `BlockAsync`, captures | 490.8 ns | 74.8 ns | **35.4 ns** | 13.9x as fast |
| `BlockEnumerable` | 481.0 ns | 23.1 ns | **20.7 ns** | 23.2x as fast |
| `BlockEnumerable`, captures | 480.6 ns | 62.7 ns | **24.8 ns** | 19.4x as fast |

A block that doesn't suspend runs **14-23x as fast** as with the System compiler.

A coroutine body is compiled once and embedded as a constant delegate. A body that captures an
enclosing variable used to be a lambda-as-value that had to be materialized on every call, which
put it at parity with SEC; the captured variables are now hoisted into cells that the state machine
carries by field, so such a body is compiled once as well.

A body that actually suspends is dominated by scheduling, not by the state machine, so all three
compilers take about the same time for it.

### Where MoveNext lives

`CompileToMethod` was never ported past .NET Framework, so SEC cannot emit a body into a
`MethodBuilder`. Its state machine holds MoveNext as a delegate in a field and invokes it on every
resume. HEC can emit into one, so the body becomes the machine's own method:

| MoveNext form | Execution | Cold compile |
|---------------|----------:|-------------:|
| `BlockAsync`, emitted into the type | 31.9 ns | 667.41 us / 85,312 B |
| `BlockAsync`, delegate field | 38.9 ns | 747.75 us / 81,752 B |
| `BlockEnumerable`, emitted into the type | 20.7 ns | 356.95 us / 43,608 B |
| `BlockEnumerable`, delegate field | 19.8 ns | 537.47 us / 45,832 B |

Allocation per call is identical either way: the delegate is built once, not per call.

**Emitting into the type is faster to compile**, by 12% for the async block and 51% for the enumerable
one. The async block also runs 22% faster. The enumerable one runs at about the same speed either way.

MoveNext is entered once per *suspension*, not once per await. An async body whose awaits complete
synchronously enters it once. A body that does suspend pays for scheduling, which hides the difference.

A `DynamicMethod` is created with visibility checks skipped while a `MethodBuilder` is not, so a
body reaching a non-public member keeps the delegate form. Emitting into the type is an
optimization and must never narrow what compiles.
`ExpressionRuntimeOptions.EmitMoveNextIntoType` forces it off.

### Coroutine compilation

Cold compile, one invocation per iteration, 25 iterations, 5 warmup. A coroutine block caches its
reduction, so a second compile of the same instance is not a compile.

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync` | 1,062.27 us | 616.87 us | **667.41 us** | 59% faster |
| `BlockAsync`, captures | 1,092.37 us | 644.04 us | **807.10 us** | 35% faster |
| `BlockEnumerable` | 765.40 us | 446.14 us | **356.95 us** | 2.1x as fast |
| `BlockEnumerable`, captures | 817.79 us | 460.27 us | **423.33 us** | 93% faster |
| NestedClosure | 94.94 us | 19.16 us | **27.37 us** | 3.5x as fast |

All three compilers are dominated here by `TypeBuilder.CreateType()`, which is why these are hundreds of
microseconds. The times vary more from run to run than those of the other tables.

Memory per compile:

| Expression | System | FEC | **HEC** | vs System |
|---|---:|---:|---:|---:|
| `BlockAsync` | 84,008 B | 59,928 B | **85,312 B** | 2% more |
| `BlockAsync`, captures | 84,816 B | 64,744 B | **109,704 B** | 29% more |
| `BlockEnumerable` | 49,416 B | 35,688 B | **43,608 B** | 12% less |
| `BlockEnumerable`, captures | 50,736 B | 36,216 B | **47,648 B** | 6% less |
| NestedClosure | 7,432 B | 1,112 B | **2,672 B** | 64% less |

HEC allocates more than SEC to compile an async block that captures a variable, because it moves the
variable into a cell. HEC also checks the jumps of the body, so that it refuses the same ones as SEC.

`BlockEnumerable` used to be the outlier, at 2.0x the System compiler's time and 2.1x its
allocation. Reducing a coroutine block builds a state machine type, and the pipeline reduces a node
more than once -- `BlockAsync` cached that and `BlockEnumerable` did not, so one compile emitted
three state machine types and used the last. It also lacked a `VisitChildren` override, so the base
implementation reduced the block and visited the state machine rather than the block's own
children: merely walking the tree built a type.

The generated enumerable type also derives from `EnumerableStateMachineBase<TResult>` rather than
implementing `IEnumerable<T>`, `IEnumerator<T>` and `IDisposable` itself. Two `GetEnumerator`
overloads, two `Current` accessors, `Reset` and `Dispose` were identical for every state machine
and were emitted per machine.

---

## Optimization Passes

HEC runs three passes over the IR before emission:

| Pass | Effect |
|------|--------|
| `StackSpillPass` | Empties the evaluation stack at exception boundaries, and converts branches leaving a protected region into `leave` |
| `PeepholePass` | Nine local rewrites: dead load elimination, store-then-reload to `dup`, `box`/`unbox.any` identity roundtrip, `dup`/`pop` cancellation, branch-to-fallthrough removal, compare-plus-branch fusion |
| `DeadCodePass` | Removes instructions after unconditional branches and unreachable label sequences |

Invoked lambdas are inlined during lowering, before these passes run.

**`PeepholePass` does not do constant folding, and it does not remove redundant casts.** Its nine
patterns are all local rewrites over adjacent instruction pairs and triples. The closest thing to a
cast rewrite is cancelling a `box T` immediately followed by `unbox.any T` on the same operand,
which is an identity roundtrip rather than a cast analysis.

These passes are why HEC produces tighter IL than SEC, which interprets and re-emits the full
expression tree, while staying within striking distance of FEC, which does similar peephole work.

### A note on the validator

`IRValidator` checks stack depth and branch targets over the IR, and it is
`[Conditional( "DEBUG" )]`. **Release builds run with no validator.** That matters because
[dotnet/runtime#135663](https://github.com/dotnet/runtime/issues/135663) is a .NET 10 regression in
which a `DynamicMethod` containing an unreachable block that branches to a join point with a
mismatched stack depth drives unbounded allocation inside the JIT, where .NET 8 and 9 threw
`VerificationException`. `DeadCodePass` is the only defence in a Release build, and it stops at the
first block boundary, so an unreachable-but-retained block is reachable state for that bug.
