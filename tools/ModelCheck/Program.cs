using Trex.ModelCheck;

// Exit code 0 only for a file that matches its published size and SHA-256. The release build treats anything else as fatal.
if (args.Length != 3 || !long.TryParse(args[1], out var expectedBytes))
{
    Console.Error.WriteLine("usage: ModelCheck <file> <expected-bytes> <expected-sha256>");
    return 2;
}

var result = ModelFileCheck.Verify(args[0], expectedBytes, args[2], out var detail);
if (result == ModelFileCheck.Result.Ok)
{
    Console.WriteLine($"ok {args[0]}");
    return 0;
}

Console.Error.WriteLine($"The speech model is not the published file: {detail}.");
return 1;
