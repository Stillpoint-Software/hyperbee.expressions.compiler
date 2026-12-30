---
layout: default
title: Async and Enumerable Blocks
description: "Compile expression trees that contain await and yield return with BlockAsync and BlockEnumerable, and make HEC the default compiler for their bodies."
nav_order: 3
---

# Async and Enumerable Blocks

Expression trees have no `await` or `yield return` of their own. [Hyperbee.Expressions](https://stillpoint-software.github.io/hyperbee.expressions/)
adds them as `BlockAsync` and `BlockEnumerable`. It is a separate package:

```bash
dotnet add package Hyperbee.Expressions
```

Each block becomes a state machine with a body of its own, so there are two things to compile: the lambda, and the body of the block. HEC
compiles both.

## Await in a tree

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

var input = Parameter( typeof( int ), "input" );
var fromResult = typeof( Task ).GetMethod( nameof( Task.FromResult ) )!.MakeGenericMethod( typeof( int ) );

var lambda = Lambda<Func<int, Task<int>>>(
    BlockAsync(
        Add( Await( Call( fromResult, input ) ), Constant( 1 ) )
    ),
    input );

var run = HyperbeeCompiler.Compile( lambda );

Console.WriteLine( await run( 41 ) );
// Output: 42
```

## Yield values from a tree

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

var start = Parameter( typeof( int ), "start" );

var lambda = Lambda<Func<int, IEnumerable<int>>>(
    BlockEnumerable(
        YieldReturn( start ),
        YieldReturn( Add( start, Constant( 1 ) ) )
    ),
    start );

var numbers = HyperbeeCompiler.Compile( lambda );

Console.WriteLine( string.Join( ", ", numbers( 5 ) ) );
// Output: 5, 6
```

## Choose what compiles the body

### When HEC compiles the lambda

HEC also compiles the body of every block in the lambda. There is nothing to set up.

### When another compiler compiles the lambda

The System compiler compiles the bodies too, unless you make HEC the default for the process. Call `UseAsDefault` when your application starts:

```csharp
HyperbeeCompiler.UseAsDefault();
```

It changes only how the bodies of blocks are compiled. It does not change `Expression.Compile()` for other expressions. `ClearDefault` undoes
it, which is useful in tests. Both methods return the builder that was the default before.

### For part of your code

`CoroutineBuilderContext.SetScope` does the same until its result is disposed, and only for the code that runs inside it:

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;
using Hyperbee.Expressions.CompilerServices;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

var lambda = Lambda<Func<IEnumerable<int>>>( BlockEnumerable( YieldReturn( Constant( 1 ) ) ) );

using ( CoroutineBuilderContext.SetScope( HyperbeeCoroutineDelegateBuilder.Instance ) )
{
    var run = lambda.Compile(); // HEC compiles the body of the block

    Console.WriteLine( run().Single() );
}
// Output: 1
```

A block keeps the body from the first time that it is compiled, so the scope has to be there for the first `Compile`.

## Captured variables

A block can read and change the variables around it, and the code around it sees the changes. HEC moves each shared variable into a small
object that both hold, so the body of the block is still compiled only once.

## Performance

A block that does not suspend runs 14-23x as fast as with the System compiler. When a block does suspend, the time goes to scheduling, and
the compilers are about equal. See [Coroutine Performance](performance/coroutines.html).
