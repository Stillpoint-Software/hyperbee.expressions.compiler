---
layout: default
title: Compile to a Method
description: "Emit a .NET expression tree into a MethodBuilder with CompileToMethod, including nested lambdas, and save the assembly to a file."
nav_order: 2
---

# Compile to a Method

`CompileToMethod` writes an expression tree into a `MethodBuilder` instead of returning a delegate. Use it when you build types at runtime
with `System.Reflection.Emit`, or generate an assembly to use later. .NET Framework had a method like it on `LambdaExpression`, but modern
.NET does not.

## Add a method to a type

The method must be `static`, and its parameters and return type must match the lambda.

```csharp
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler;

var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "Generated" ), AssemblyBuilderAccess.Run );
var type = assembly.DefineDynamicModule( "Generated" ).DefineType( "Calculator", TypeAttributes.Public );

var method = type.DefineMethod(
    "Add",
    MethodAttributes.Public | MethodAttributes.Static,
    typeof( int ),
    [typeof( int ), typeof( int )] );

var a = Expression.Parameter( typeof( int ), "a" );
var b = Expression.Parameter( typeof( int ), "b" );

HyperbeeCompiler.CompileToMethod( Expression.Lambda( Expression.Add( a, b ), a, b ), method );

var add = type.CreateType().GetMethod( "Add" )!.CreateDelegate<Func<int, int, int>>();

Console.WriteLine( add( 10, 32 ) );
// Output: 42
```

## Save an assembly to a file

Nothing that the method needs stays in memory, so its assembly can be saved with `PersistedAssemblyBuilder`, which .NET 9 added.

```csharp
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler;

var path = Path.Combine( Path.GetTempPath(), "Greetings.dll" );

var assembly = new PersistedAssemblyBuilder( new AssemblyName( "Greetings" ), typeof( object ).Assembly );
var type = assembly.DefineDynamicModule( "Greetings" ).DefineType( "Greeter", TypeAttributes.Public );

var method = type.DefineMethod(
    "Greet",
    MethodAttributes.Public | MethodAttributes.Static,
    typeof( string ),
    [typeof( string )] );

Expression<Func<string, string>> greet = name => "Hello, " + name;

HyperbeeCompiler.CompileToMethod( greet, method );

type.CreateType();
assembly.Save( path );

var greeter = Assembly.LoadFrom( path ).GetType( "Greeter" )!;

Console.WriteLine( greeter.GetMethod( "Greet" )!.Invoke( null, ["Ann"] ) );
// Output: Hello, Ann
```

## What a tree can contain

### Nested lambdas

A nested lambda becomes another static method on the same type. Lambdas that capture the same variable share it, as they do with `Compile`.

### Async and enumerable blocks

A [`BlockAsync` or `BlockEnumerable`](coroutines.html) becomes a state machine type in the same module. A saved assembly that has one
needs `Hyperbee.Expressions` when it runs.

### Constants

A constant must have a value that IL can hold or create:

- numbers, `bool`, `char`, `string`, enums and `null`
- `decimal`, `DateTime`, `DateTimeOffset`, `TimeSpan` and `Guid`
- `Type`

### What it does not support

These throw a `NotSupportedException`, because they refer to an object in memory. `Compile` accepts all three.

- a constant that holds any other object
- a quoted expression tree
- a `Dynamic` expression

Pass such an object to the method as a parameter instead.

## Handle a failure

`TryCompileToMethod` returns `false` when it can't compile the tree. The method then has no usable body, so define a new one before you try
something else.

## Instance methods

`CompileToInstanceMethod` has no check for `static`. The first parameter of the lambda is `this`:

```csharp
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler;

var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "Generated" ), AssemblyBuilderAccess.Run );
var type = assembly.DefineDynamicModule( "Generated" ).DefineType( "Names", TypeAttributes.Public, typeof( List<string> ) );

var method = type.DefineMethod( "First", MethodAttributes.Public, typeof( string ), Type.EmptyTypes );

Expression<Func<List<string>, string>> first = names => names[0];

HyperbeeCompiler.CompileToInstanceMethod( first, method );

dynamic list = Activator.CreateInstance( type.CreateType() )!;
list.Add( "Ann" );

Console.WriteLine( list.First() );
// Output: Ann
```
