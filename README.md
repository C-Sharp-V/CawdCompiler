# Contract Analysis With Dafny - Compiler

The CAWD compiler is a background process used by other processes when they need to validate a C# code base. There is at most one instance of the compiler at any given time. It is started on demand and ends after some inactive time, in a way similar to the VSCompiler process that Visual Studio launches.
