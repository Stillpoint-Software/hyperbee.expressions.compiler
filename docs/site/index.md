---
layout: default
title: Fast expression tree compiler for .NET
description: "Hyperbee.Expressions.Compiler is a fast, drop-in replacement for Expression.Compile() in .NET. It compiles trees that FastExpressionCompiler declines."
nav_order: 1
tableOfContents: false
hero:
  title: Compile expression trees faster
  tagline: A drop-in replacement for Expression.Compile() that compiles 10-46x as fast in the published benchmarks.
  image:
    alt: Hyperbee logo
    light: ../starlight/src/assets/hyperbee-light.svg
    dark: ../starlight/src/assets/hyperbee-dark.svg
  actions:
    - text: Compare the compilers
      link: comparison.html
      icon: right-arrow
    - text: View on GitHub
      link: https://github.com/Stillpoint-Software/hyperbee.expressions.compiler
      icon: external
      variant: minimal
---

## Installation

```bash
dotnet add package Hyperbee.Expressions.Compiler
```

## Quick Start

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

var a = Expression.Parameter( typeof( int ), "a" );
var b = Expression.Parameter( typeof( int ), "b" );
var lambda = Expression.Lambda<Func<int, int, int>>( Expression.Add( a, b ), a, b );

var add = HyperbeeCompiler.Compile( lambda ); // instead of lambda.Compile()
Console.WriteLine( add( 1, 2 ) );             // 3
```

To inject the compiler, register it as an `IExpressionCompiler`:

```csharp
services.AddSingleton<IExpressionCompiler>( HyperbeeExpressionCompiler.Instance );
```

See the [published benchmarks](performance.html) for how the speed was measured.

---

## Topics

| Topic | Description |
|-------|-------------|
| [Comparison](comparison.html) | When to use HEC, FastExpressionCompiler or `Expression.Compile()` |
| [Overview](overview.html) | Architecture, compilation pipeline, optimization passes |
| [API Reference](api.html) | `HyperbeeCompiler`, `HyperbeeExpressionCompiler`, `CompileToMethod` |
| [Diagnostics](diagnostics.html) | IR capture, `CompilerDiagnostics`, `IRFormatter` |
| [Performance](performance.html) | Benchmarks vs System compiler and FastExpressionCompiler |

---

## Highlights

- Compiles **10-46x as fast** as the System compiler
- Compiles large expressions faster than FastExpressionCompiler (FEC), which is faster on small ones
- Runs coroutines that don't suspend **14-23x as fast** as the System compiler
- Supports all expression patterns -- including those FEC does not support
- Fully compatible with `AsyncBlockExpression` state machines via ambient context
- `IExpressionCompiler` interface for DI-friendly injection

Coroutines here means `BlockAsync` and `BlockEnumerable`, the async/await and yield-return
expression tree nodes from
[Hyperbee.Expressions](https://github.com/Stillpoint-Software/hyperbee.expressions), a separate
package. The compiler needs only `Hyperbee.Expressions.Abstractions`; add that package if you
want the nodes themselves.
