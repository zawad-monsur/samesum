using Samesum.App;

return args switch
{
    ["scan", ..] => await Commands.ScanAsync(args[1..]),
    ["package", ..] => await Commands.PackageAsync(args[1..]),
    ["run", ..] => await Commands.RunAsync(args[1..]),
    ["convert", ..] => await Commands.ConvertAsync(args[1..]),
    ["compare", ..] => Commands.Compare(args[1..]),
    ["help" or "--help" or "-h", ..] => Commands.Help(),
    ["serve", ..] => await Server.RunAsync(args[1..]),
    [] => await Server.RunAsync([], window: true),
    _ => Commands.Unknown(args[0]),
};
