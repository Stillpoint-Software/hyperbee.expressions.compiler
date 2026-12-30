---
layout: default
title: Comparison
nav_order: 1.5
description: "Hyperbee.Expressions.Compiler compared with Expression.Compile() and FastExpressionCompiler: correctness, speed, allocation, and when to choose each."
---

# Comparison with Expression.Compile() and FastExpressionCompiler

`Hyperbee.Expressions.Compiler` (HEC) and
[FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) (FEC) both replace
`Expression.Compile()`, and both are many times as fast. They differ by a few microseconds on small
expressions. The bigger difference is correctness.

## Which one to choose

### Hyperbee.Expressions.Compiler

- You want speed and correct results for every kind of expression tree.
- You compile large expressions.
- You write trees with nested lambdas into a `MethodBuilder`.
- You run `BlockAsync` or `BlockEnumerable`.

### FastExpressionCompiler

- It handles your expression trees, they are small, and every microsecond or kilobyte of compile cost counts.

### Expression.Compile()

- You compile a few lambdas once and keep them, so compile time doesn't matter.
- You target Native AOT, where IL can't be generated at runtime.

## Correctness

This project runs 24,090 test cases from .NET's own expression compiler tests. On .NET 11, 29 of them
don't apply to HEC, and **HEC passes all of the other 24,061**.

### Test results

We ran the same cases with FEC in place of HEC:

| .NET 11 | HEC | FEC 6.0.0 |
|---------|----:|----------:|
| **Passed** | **24,061** | 19,200 |
| Declined the expression | 0 | 1,575 |
| Wrong result, or a missing or wrong exception | 0 | 1,234 |
| Invalid program | 0 | 433 |
| Ended or hung the process | 0 | 1,619 |

- **Many of the FEC cases share a cause**, because one test often repeats an expression over many types.
- **FEC ran with its fallback turned off.** With the fallback on, which is its default, 20,714 pass.
- **The run continued after each crash**, so every case has a result.

### The tests that HEC skips

None of the 29 is an expression that HEC fails to compile.

| Tests | Reason |
|------:|--------|
| 17 | They compare the exact IL text that the System compiler writes. |
| 8 | They expect the System compiler to fail, on a static member in an initializer or a `try` inside an exception filter. HEC compiles and runs these. |
| 3 | They fail with the System compiler too, and are recorded as .NET issues. |
| 1 | It expects a lambda with 65,535 parameters to be refused when it is compiled. HEC refuses it when it is called. |

On .NET 10, HEC skips 6 more, because they use a type that .NET 10 doesn't make public. Each reason is recorded in
[`AcceptedDifferences.cs`](https://github.com/Stillpoint-Software/hyperbee.expressions.compiler/blob/main/test/Hyperbee.Expressions.Compiler.Tests.Microsoft/Support/AcceptedDifferences.cs).

## Speed and allocation

| | System | FEC 6.0.0 | HEC |
|-|--------|-----------|-----|
| Compile speed | Baseline | 14-58x as fast | 10-46x as fast |
| Large expression (200 conditions) | 4,553 us | 319 us | 147 us |
| Allocation per compile, no closures | Highest | Lowest | 23-56% less than System |
| `BlockAsync` and `BlockEnumerable` | Supported | Supported | Supported, fastest to run when the body doesn't suspend |

See [Performance](performance.html) for the full tables and how they were measured.

## Trees that behave differently

Checked on 2026-12-27 with FEC 6.0.0 and HEC 1.7.13, on .NET 10 and .NET 11. Both runtimes gave the
same results. HEC matched the System compiler in every row.

### FEC declines

`CompileFast()` falls back to the System compiler by default, so the result is correct but there is no speedup.

| Expression | System and HEC |
|------------|----------------|
| Catch with a filter | Runs the filter |
| `Not( bool? )` | Compiles |
| `Negate( int? )` | Compiles |
| `RuntimeVariables` | Compiles |

### FEC gives a different result

No fallback happens in these cases.

| Expression | System and HEC | FEC 6.0.0 |
|------------|----------------|-----------|
| `0u < uint.MaxValue` | `true` | `false` |
| `0ul < ulong.MaxValue` | `true` | `false` |
| `NegateChecked( int.MinValue )` | `OverflowException` | `int.MinValue` |
| `ConvertChecked( uint.MaxValue, typeof( int ) )` | `OverflowException` | `-1` |
| `ConvertChecked( ulong.MaxValue, typeof( long ) )` | `OverflowException` | `-1` |
| `Or( (bool?) null, true )` | `true` | `null` |
| `And( (bool?) null, false )` | `false` | `null` |
| `PostIncrementAssign` on a `double` of 1.0, then read it | `2` | `1` |
| `ListInit` on a `HashSet<int>` | `{1, 2}` | `InvalidProgramException` |
| `Rethrow` in a `try` nested inside a `catch` | Rethrows | `InvalidProgramException` |
| `OnesComplement( int? )` | `-6` for `5` | Ends the process |

### Reproduce a case

```csharp
using System.Linq.Expressions;
using FastExpressionCompiler;
using Hyperbee.Expressions.Compiler;

var a = Expression.Parameter( typeof( uint ), "a" );
var b = Expression.Parameter( typeof( uint ), "b" );
var lambda = Expression.Lambda<Func<uint, uint, bool>>( Expression.LessThan( a, b ), a, b );

Console.WriteLine( lambda.Compile()( 0, uint.MaxValue ) );                  // True
Console.WriteLine( HyperbeeCompiler.Compile( lambda )( 0, uint.MaxValue ) ); // True
Console.WriteLine( lambda.CompileFast()( 0, uint.MaxValue ) );              // False with FEC 6.0.0
```

Pass `ifFastFailedReturnNull: true` to `CompileFast` to see when it declines. Without that argument,
the fallback hides it.

A newer FEC release may change these results. The test suite records each known gap, and setting
`HYPERBEE_FEC_RECHECK=1` runs all but the ones that end the process.

## Emitting into a MethodBuilder

`Expression.Compile()` cannot do this on modern .NET. FEC offers `CompileFastToIL`, which returns
`false` when it declines. HEC offers `CompileToMethod`. Checked on .NET 11.

| Expression | HEC | FEC 6.0.0 |
|------------|-----|-----------|
| `Add( a, b )` | Emits | Emits |
| `decimal` constant | Emits | Emits |
| `Guid` constant | Emits | Declines |
| Nested lambda | Emits | Declines |
| Nested lambda that captures a parameter | Emits | Declines |

## Limits of HEC

### Native AOT

HEC generates IL at runtime, so it does not work with Native AOT.

### CompileToMethod

`CompileToMethod` rejects `Dynamic` expressions, quoted expression trees, and constants that refer
to objects in memory. `Compile()` accepts them. See [Compile to a Method](compile-to-method.html#what-a-tree-can-contain).
