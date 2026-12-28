---
layout: default
title: Comparison
nav_order: 1.5
description: >-
  Hyperbee.Expressions.Compiler compared with FastExpressionCompiler and Expression.Compile():
  which expression trees each one compiles, speed, allocation, and when to choose each.
---

# Comparison with FastExpressionCompiler and Expression.Compile()

`Hyperbee.Expressions.Compiler` (HEC) and
[FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) (FEC) both replace
`Expression.Compile()` with something faster.

- **Choose FEC** when it handles your expression trees, and they are small or allocation matters most.
- **Choose HEC** when FEC declines your trees or gives a different result, when you emit trees with
  nested lambdas into a `MethodBuilder`, or when you compile large expressions.
- **Choose `Expression.Compile()`** when compile time does not matter, or when you target Native AOT.

---

## Expression trees that behave differently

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

### FEC compiles, and the result differs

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

### Emitting into a MethodBuilder

`Expression.Compile()` cannot do this on modern .NET. FEC offers `CompileFastToIL`, which returns
`false` when it declines. HEC offers `CompileToMethod`. Checked on .NET 11.

| Expression | HEC | FEC 6.0.0 |
|------------|-----|-----------|
| `Add( a, b )` | Emits | Emits |
| `decimal` constant | Emits | Emits |
| `Guid` constant | Emits | Declines |
| Nested lambda | Emits | Declines |
| Nested lambda that captures a parameter | Emits | Declines |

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

---

## Speed and allocation

| | System | FEC 6.0.0 | HEC |
|-|--------|-----------|-----|
| Compile speed | Baseline | 14-58x as fast | 10-46x as fast |
| Large expression (200 conditions) | 4,553 us | 319 us | 147 us |
| Allocation per compile, no closures | Highest | Lowest | 23-56% less than System |
| `BlockAsync` and `BlockEnumerable` | Supported | Supported | Supported, fastest to run when the body doesn't suspend |

See [Performance](performance.md) for the full tables and how they were measured.

---

## Limits of HEC

- HEC generates IL at runtime, so it does not suit Native AOT.
- `CompileToMethod` rejects `Dynamic` expressions, quoted expression trees, and constants that refer
  to objects in memory. `Compile()` accepts them.
