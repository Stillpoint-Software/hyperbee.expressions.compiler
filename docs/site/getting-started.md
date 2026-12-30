---
layout: default
title: Getting Started
description: "Install Hyperbee.Expressions.Compiler, compile an expression tree to a delegate, handle failures, and register the compiler for dependency injection."
nav_order: 1
---

# Getting Started

Hyperbee.Expressions.Compiler (HEC) compiles a `LambdaExpression` to a delegate. It takes the same input as `Expression.Compile()`
and returns the same type, so you can change one call at a time.

## Install the package

```bash
dotnet add package Hyperbee.Expressions.Compiler
```

The package targets `net11.0`, `net10.0` and `netstandard2.1`. A project on .NET 8 or 9 uses the `netstandard2.1` build.
HEC generates IL at runtime, so it does not support Native AOT.

## Compile a lambda

### From an expression tree

Pass the lambda to `HyperbeeCompiler.Compile`:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

var price = Expression.Parameter( typeof( decimal ), "price" );
var rate = Expression.Parameter( typeof( decimal ), "rate" );

var lambda = Expression.Lambda<Func<decimal, decimal, decimal>>(
    Expression.Multiply( price, rate ), price, rate );

var total = HyperbeeCompiler.Compile( lambda );

Console.WriteLine( total( 20m, 1.5m ) );
// Output: 30.0
```

### From a C# lambda

An expression that the C# compiler built works the same way. `CompileHyperbee` is an extension method that does the same as `Compile`:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

Expression<Func<string, bool>> isLong = text => text.Length > 5;

var test = isLong.CompileHyperbee();

Console.WriteLine( test( "expression" ) );
// Output: True
```

### When the delegate type is not known

A plain `LambdaExpression` compiles to a `Delegate`. Cast it to the type that you expect:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

LambdaExpression lambda = Expression.Lambda( Expression.Constant( 42 ) );

var answer = (Func<int>) HyperbeeCompiler.Compile( lambda );

Console.WriteLine( answer() );
// Output: 42
```

## Handle a failure

`Compile` throws when it can't compile a tree. Two other methods don't:

| Method | When HEC can't compile the tree |
|:-------|:--------------------------------|
| `Compile` | Throws |
| `TryCompile` | Returns `null` |
| `CompileWithFallback` | Uses `Expression.Compile()` |

`CompileWithFallback` hides the reason for a failure. While you move code over from `Expression.Compile()`, use `Compile` in your tests, so
that a problem shows up there.

## Reuse the delegate

Compiling costs microseconds and a call costs nanoseconds, so keep a delegate that you call more than once. HEC does not cache
anything itself: each call to `Compile` compiles the tree again.

```csharp
using System.Collections.Concurrent;
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

var getters = new ConcurrentDictionary<(Type, string), Func<object, object>>();

var length = GetGetter( typeof( string ), "Length" );

Console.WriteLine( length( "hyperbee" ) );
// Output: 8

Func<object, object> GetGetter( Type type, string property ) =>
    getters.GetOrAdd( (type, property), key =>
    {
        var target = Expression.Parameter( typeof( object ), "target" );
        var value = Expression.Property( Expression.Convert( target, key.Item1 ), key.Item2 );

        return HyperbeeCompiler.Compile( Expression.Lambda<Func<object, object>>(
            Expression.Convert( value, typeof( object ) ), target ) );
    } );
```

All methods of `HyperbeeCompiler` can be called from several threads at once.

## Use dependency injection

Code that should not depend on one compiler can take an `IExpressionCompiler`. `HyperbeeExpressionCompiler.Instance` implements it:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions;
using Hyperbee.Expressions.Compiler;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddSingleton<IExpressionCompiler>( HyperbeeExpressionCompiler.Instance );
services.AddSingleton<Rules>();

using var provider = services.BuildServiceProvider();

Console.WriteLine( provider.GetRequiredService<Rules>().IsAdult( 21 ) );
// Output: True

public class Rules( IExpressionCompiler compiler )
{
    public Func<int, bool> IsAdult { get; } = compiler.Compile<Func<int, bool>>( age => age >= 18 );
}
```

## Next steps

- [Comparison](comparison.html) shows HEC, FastExpressionCompiler and `Expression.Compile()` side by side.
- [Compile to a Method](compile-to-method.html) writes a tree into a type that you build, or into an assembly file.
- [Async and Enumerable Blocks](coroutines.html) covers trees with `await` and `yield return`.
- [API Reference](api.html) lists every method.
