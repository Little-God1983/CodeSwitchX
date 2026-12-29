using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Plays Claude Code in the tests of the chat host (#530), by the script "script.jsonl" of the folder it is started in. A line of it is one of:
//   {"wait":"words"}               reads its input up to a line with these words
//   {"repeat":3,"line":{...}}      writes a line that often
//   {"big":4000000}                writes a line that long
//   {"stderr":"words"}             writes to its error output
//   {"deaf":true}                  goes on after its input has ended, until it is killed
//   {"starts":true}                starts a program that runs for two minutes, and leaves its process id in started.txt
//   {"exit":1}                     ends
//   anything else                  is written as it is, with $id as the uuid of the last message read
// After the script it reads until its input ends. It leaves its input in input.jsonl, its arguments in args.txt, its environment in env.txt and
// its process id in pid.txt, one name after the other, the id last.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var heard = new StreamWriter(new FileStream("input.jsonl", FileMode.Append, FileAccess.Write, FileShare.ReadWrite), utf8) { AutoFlush = true };

File.WriteAllLines("args.txt", args);
File.WriteAllLines("env.txt", Environment.GetEnvironmentVariables().Keys.Cast<string>().Select(k => $"{k}={Environment.GetEnvironmentVariable(k)}"));
File.WriteAllText("pid.new", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
File.Move("pid.new", "pid.txt", overwrite: true);

var lastId = "";
foreach (var line in File.ReadAllLines("script.jsonl"))
{
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }

    var step = JsonNode.Parse(line)!.AsObject();
    if (step["wait"] is { } words)
    {
        while (true)
        {
            if (Read() is not { } read)
            {
                return 0;
            }

            if (read.Contains((string)words!, StringComparison.Ordinal))
            {
                break;
            }
        }
    }
    else if (step["repeat"] is { } times)
    {
        for (var i = 0; i < (int)times; i++)
        {
            output.WriteLine(step["line"]!.ToJsonString());
        }
    }
    else if (step["big"] is { } length)
    {
        output.WriteLine("""{"type":"user","message":{"role":"user","content":"X"}}""".Replace("X", new string('x', (int)length), StringComparison.Ordinal));
    }
    else if (step["stderr"] is { } trouble)
    {
        Console.Error.WriteLine((string)trouble!);
    }
    else if (step["deaf"] is not null)
    {
        Thread.Sleep(Timeout.Infinite);
    }
    else if (step["starts"] is not null)
    {
        var info = new System.Diagnostics.ProcessStartInfo("ping", "-n 120 127.0.0.1") { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        File.WriteAllText("started.new", System.Diagnostics.Process.Start(info)!.Id.ToString(CultureInfo.InvariantCulture));
        File.Move("started.new", "started.txt", overwrite: true);
    }
    else if (step["exit"] is { } code)
    {
        return (int)code;
    }
    else
    {
        output.WriteLine(line.Replace("$id", lastId, StringComparison.Ordinal));
    }
}

while (Read() is not null)
{
}

return 0;

string? Read()
{
    var line = input.ReadLine();
    if (line is null)
    {
        return null;
    }

    heard.WriteLine(line);
    using var document = JsonDocument.Parse(line);
    if (document.RootElement.TryGetProperty("uuid", out var id))
    {
        lastId = id.GetString()!;
    }

    return line;
}
