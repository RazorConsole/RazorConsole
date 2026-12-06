// Copyright (c) RazorConsole. All rights reserved.

using CustomTerminal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using RazorConsole.Core.Rendering;

var builder = Host.CreateDefaultBuilder(args)
    .UseRazorConsole<CustomTerminal.Components.App>(configure: hostBuilder =>
    {
        // Registered after UseRazorConsole, so it replaces the console backend.
        hostBuilder.ConfigureServices(services => services.AddSingleton<ITerminal, PlainTextTerminal>());
    });

await builder.Build().RunAsync();
