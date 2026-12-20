// Pulsar (SE2 Plugin Loader) compiles the .cs files directly, without MSBuild's implicit usings: these are the SDK's
// implicit usings, spelled out so a Pulsar build and a dotnet build compile the same code.
global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Net.Http;
global using System.Threading;
global using System.Threading.Tasks;
