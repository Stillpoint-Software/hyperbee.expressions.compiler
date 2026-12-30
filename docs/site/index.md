---
layout: default
title: Fast expression tree compiler for .NET
description: "Hyperbee.Expressions.Compiler is a fast, drop-in replacement for Expression.Compile() in .NET. It passes every one of .NET's own expression compiler tests that applies to it."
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
    - text: Get started
      link: getting-started.html
      icon: right-arrow
    - text: View on GitHub
      link: https://github.com/Stillpoint-Software/hyperbee.expressions.compiler
      icon: external
      variant: minimal
---

```bash
dotnet add package Hyperbee.Expressions.Compiler
```

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

var a = Expression.Parameter( typeof( int ), "a" );
var b = Expression.Parameter( typeof( int ), "b" );
var lambda = Expression.Lambda<Func<int, int, int>>( Expression.Add( a, b ), a, b );

var add = HyperbeeCompiler.Compile( lambda ); // instead of lambda.Compile()

Console.WriteLine( add( 1, 2 ) );
// Output: 3
```

Hyperbee.Expressions.Compiler (HEC) turns a `System.Linq.Expressions` tree into a delegate, as `Expression.Compile()` does,
in a fraction of the time. Use it where your application compiles expressions while it runs, such as in rule engines, mappers,
serializers and dynamic queries.

## Features

- **Fast:** Compiles 10-46x as fast as .NET's own compiler in the [benchmarks](performance.html).
- **Correct:** Passes all 24,061 of [.NET's own test cases that apply to it](comparison.html#correctness) on .NET 11.
- **Drop-in:** Takes the same lambda and returns the same delegate type.
- **Emits methods:** Writes a tree into a `MethodBuilder`, [with nested lambdas and closures](compile-to-method.html).
- **Runs async trees:** Compiles the [async and enumerable blocks](coroutines.html) of Hyperbee.Expressions.

## Documentation

<div class="hb-cards">

<div>

### Use the compiler

Install the package, replace a call to `Compile()`, handle failures, and register the compiler for dependency injection.

[Getting started](getting-started.html) · [API reference](api.html) · [Diagnostics](diagnostics.html)

</div>

<div>

### Choose a compiler

HEC, FastExpressionCompiler and `Expression.Compile()` side by side: test results, speed, and trees that behave differently.

[Comparison](comparison.html) · [Performance](performance.html)

</div>

<div>

### Go further

Save expressions in an assembly, or compile trees that contain `await` and `yield return`.

[Compile to a method](compile-to-method.html) · [Async and enumerable blocks](coroutines.html)

</div>

<div>

### Understand the internals

Follow a tree through lowering, the optimization passes and IL, and see what a compiled delegate holds.

[How it works](overview.html) · [Optimization passes](overview/passes.html) · [Delegates and closures](overview/delegates.html)

</div>

</div>

## Credits

- [FastExpressionCompiler](https://github.com/dadhi/FastExpressionCompiler) by Maksim Volkau, which pioneered fast expression compilation for .NET.
- [System.Linq.Expressions](https://learn.microsoft.com/en-us/dotnet/api/system.linq.expressions), the reference for correct behavior.
- [Starlight](https://starlight.astro.build/) for the documentation theme.

## Contributing

We welcome contributions! Please see our [Contributing Guide](https://github.com/Stillpoint-Software/.github/blob/main/.github/CONTRIBUTING.md)
for more details.
