# Contract Analysis With Dafny - Compiler

[![Build status](https://ci.appveyor.com/api/projects/status/yxdxg6u9qvyyyswv?svg=true)](https://ci.appveyor.com/project/dlebansais/cawdcompiler)
[![codecov](https://codecov.io/gh/C-Sharp-V/CawdCompiler/graph/badge.svg?token=E6DTMZ8QMI)](https://codecov.io/gh/C-Sharp-V/CawdCompiler)
[![CodeFactor](https://www.codefactor.io/repository/github/c-sharp-v/cawdcompiler/badge)](https://www.codefactor.io/repository/github/c-sharp-v/cawdcompiler)
[![Mutation testing badge](https://img.shields.io/endpoint?style=flat&url=https%3A%2F%2Fbadge-api.stryker-mutator.io%2Fgithub.com%2FC-Sharp-V%2FCawdCompiler%2Fmaster)](https://dashboard.stryker-mutator.io/reports/github.com/C-Sharp-V/CawdCompiler/master)
[![NuGet](https://img.shields.io/nuget/v/C-Sharp-V.CawdCompiler.svg)](https://www.nuget.org/packages/C-Sharp-V.CawdCompiler)

The CAWD compiler is a background process used by other processes when they need to validate a C# code base. There is at most one instance of the compiler at any given time. It is started on demand and ends after some inactive time, in a way similar to the VSCompiler process that Visual Studio launches.
