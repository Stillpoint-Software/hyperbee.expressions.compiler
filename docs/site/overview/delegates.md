---
layout: default
title: Delegates and Closures
description: "What a delegate from Hyperbee.Expressions.Compiler holds, how nested lambdas share captured variables, and when a lambda needs a closure."
parent: How It Works
nav_order: 2
---

# Delegates and Closures

`Compile` returns an ordinary delegate over a `DynamicMethod`. This page explains what the delegate holds, and how lambdas inside a tree share
variables.

## The target

Every compiled delegate is bound to a `Closure` object, the same .NET class that `Expression.Compile()` uses. It has two arrays:

| Field | Holds |
|:------|:------|
| `Constants` | Objects that the code refers to and that IL can't hold |
| `Locals` | Variables captured from the lambda around it |

A delegate that needs neither still gets a target, because [the runtime calls a bound delegate faster](../performance/execution.html#why-delegates-are-bound-to-a-target).

### Argument numbers

The target is the first argument of the method, so the parameters of the lambda start at 1. That is why `LoadArg 1` loads the first parameter in
an [IR listing](../diagnostics.html#read-a-listing).

### Object lifetime

The delegate keeps its constants alive. An object in an `Expression.Constant` can't be collected until the delegate can.

## Closures

A lambda that is used as a value becomes a delegate each time the code around it runs. If it uses a variable from outside, it is a closure.

```csharp
using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

var count = Expression.Parameter( typeof( int ), "count" );
var next = Expression.Lambda<Func<int>>( Expression.PreIncrementAssign( count ) );

var create = HyperbeeCompiler.Compile( Expression.Lambda<Func<int, Func<int>>>( next, count ) );

var first = create( 0 );
var second = create( 10 );

first();

Console.WriteLine( first() );
Console.WriteLine( second() );
// Output: 2
// Output: 11
```

### Shared variables

A captured variable lives in an object that every lambda using it refers to. When one lambda changes it, the others see the new value.

### Compiled once

HEC compiles the lambda once. For each closure it copies the delegate and gives the copy its own variables, which is
[6-7x as fast](../performance/compilation.html#creating-closures) as the System compiler.

## Lambdas without a closure

### Invoked in place

`Expression.Invoke( lambda, args )` doesn't create a delegate. The body becomes part of the code around it, so a variable that it uses is an
ordinary local variable, and calling it allocates nothing.

### Bodies of async and enumerable blocks

The body of a [block](../coroutines.html) runs later, but it doesn't need a new delegate for each call either. The state machine holds the
captured variables in its fields.
