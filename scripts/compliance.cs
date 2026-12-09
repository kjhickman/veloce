#!/usr/bin/env dotnet
#:include Shell.cs
using System.ComponentModel;

var engine = Shell.Publish("candidate");
foreach (var fastchess in new[] { "fastchess", "fast-chess" })
{
    try
    {
        Shell.Stream(fastchess, "--compliance", engine);
        return;
    }
    catch (Win32Exception)
    {
    }
}

Shell.Fail<int>("fastchess was not found on PATH.");
