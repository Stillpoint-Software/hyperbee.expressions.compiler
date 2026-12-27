# Copies Microsoft's tests for System.Linq.Expressions from dotnet/runtime, and makes them compile
# their trees with HyperbeeCompiler. See README.md.
#
#   ./update.ps1 -Commit <commit of dotnet/runtime>

param( [Parameter( Mandatory )] [string] $Commit )

$ErrorActionPreference = 'Stop'

$tests = 'src/libraries/System.Linq.Expressions/tests'
$target = Join-Path $PSScriptRoot 'dotnet-runtime'
$clone = Join-Path ([IO.Path]::GetTempPath()) "dotnet-runtime-$([Guid]::NewGuid())"

function Invoke-Git
{
    git -C $clone @args
    if ( $LASTEXITCODE -ne 0 ) { throw "git $args failed" }
}

try
{
    # Only the tests, and only this commit

    New-Item -ItemType Directory $clone | Out-Null
    Invoke-Git init --quiet
    Invoke-Git config core.autocrlf false
    Invoke-Git remote add origin https://github.com/dotnet/runtime
    Invoke-Git sparse-checkout set --no-cone /LICENSE.TXT "/$tests/"
    Invoke-Git fetch --quiet --depth 1 --filter=blob:none origin $Commit
    Invoke-Git checkout --quiet FETCH_HEAD

    if ( Test-Path $target ) { Remove-Item -Recurse -Force $target }
    New-Item -ItemType Directory $target | Out-Null
    Copy-Item (Join-Path $clone 'LICENSE.TXT') $target

    # Left out: what tests .NET's own interpreter, caches or trimming, and the assembly's attributes

    $left = 'InterpreterTests.cs', 'CallSiteCachingTests.cs', 'AssemblyInfo.cs'
    $root = Join-Path $clone $tests

    Get-ChildItem $root -Recurse -Filter *.cs |
        Where-Object { $_.Name -notin $left -and $_.FullName -notmatch 'TrimmingTests' } |
        ForEach-Object {
            $file = Join-Path $target ([IO.Path]::GetRelativePath( $root, $_.FullName ))
            $text = [IO.File]::ReadAllText( $_.FullName )

            # Each tree is compiled by HecCompile, which is in Support/HyperbeeCompile.cs

            if ( $_.Name -ne 'ILPrinter.cs' )
            {
                $argument = 'useInterpreter|useInterperter|useInterpretation|_preferInterpretation|preferInterpretation(: ?(true|false))?|true|false|'
                $text = [regex]::Replace( $text, "(?<!act)\.Compile\(($argument)\)", '.HecCompile($1)' )
            }

            # .NET's interpreter isn't what is tested, so each theory runs once

            if ( $_.Name -eq 'HelperTypes.cs' )
            {
                $text = [regex]::Replace( $text, 'new object\[\] \{true\},(\r?\n) {20}\}\r?\n {20}:', '}$1                    :' )
            }

            if ( $_.Name -like '*PerCompilationType*' )
            {
                $text = $text.Replace( 'new object[] { false, true } : new object[] { false }', 'new object[] { false } : new object[] { false }' ).Replace( 'yield return withTrue;', '' )
            }

            New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
            [IO.File]::WriteAllText( $file, $text )
        }

    Write-Host "Copied $((Get-ChildItem $target -Recurse -Filter *.cs).Count) files. Put the commit in README.md, and run the tests."
}
finally
{
    if ( Test-Path $clone ) { Remove-Item -Recurse -Force $clone }
}
