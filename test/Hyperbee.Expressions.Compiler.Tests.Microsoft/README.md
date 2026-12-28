# Microsoft's tests, run against this compiler

`dotnet-runtime/` holds Microsoft's own tests for `System.Linq.Expressions`. They are copied from
[dotnet/runtime](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Linq.Expressions/tests)
at commit `83d6db9706cf44e29cf650e0c08e571d9fe7a773`, under the MIT license in `dotnet-runtime/LICENSE.TXT`.

The tests are not edited by hand. `update.ps1` copies them and makes one change: a tree is compiled by
`HecCompile` instead of `Compile`, which calls `HyperbeeCompiler`.

## Run them

```
dotnet test test/Hyperbee.Expressions.Compiler.Tests.Microsoft
```

They run with the other tests on every pull request.

To see what .NET's own compiler does with the same tests, set `MICROSOFT_TESTS_COMPILER` to `System`.
About 20 of them fail there. Some are open issues in .NET, and the others compare its IL with a fixed
text.

## When a test fails

.NET's compiler is right unless it is shown not to be, so fix this one. Write a small test in
`Hyperbee.Expressions.Compiler.Tests` first, because a test here can be hard to read.

`Support/AcceptedDifferences.cs` lists the tests that are left out, each with its reason. A test belongs
there only if it looks inside .NET's compiler, or fails with .NET's compiler too.

## Update them

```
./update.ps1 -Commit <a commit of dotnet/runtime>
```

Then change the commit in this file. If the tests need another helper of dotnet/runtime, add it to
`Support/TestInfrastructure.cs`.
