using System.Text;
using TidyUpMyFiles.Cli;

// Names with accents or other scripts must print correctly (no byte order mark in redirected output).
Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
return Commands.Run(args, Console.Out, Console.Error);
