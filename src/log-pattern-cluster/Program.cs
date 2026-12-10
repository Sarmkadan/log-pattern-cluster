// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using LogPatternCluster;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var commands = new Commands(Console.Out, Console.Error);
return await commands.RunAsync(args, cts.Token).ConfigureAwait(false);
