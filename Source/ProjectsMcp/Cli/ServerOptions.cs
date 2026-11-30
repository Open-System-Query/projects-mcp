namespace ProjectsMcp.Cli;

public sealed class ServerOptions
{
    public Boolean UseHttp { get; init; }

    public String Host { get; init; } = "127.0.0.1";

    public Int32 Port { get; init; } = 3847;

    public String DataFilePath { get; init; } = ResolveDefaultDataPath();

    public String? AuthToken { get; init; }

    public Boolean ShowHelp { get; init; }

    public Boolean ShowVersion { get; init; }

    public static ServerOptions Parse(String[] arguments)
    {
        Boolean useHttp = false;
        String host = "127.0.0.1";
        Int32 port = 3847;
        String? dataPath = Environment.GetEnvironmentVariable("PROJECTS_MCP_DATA");
        String? authToken = Environment.GetEnvironmentVariable("PROJECTS_MCP_TOKEN");
        Boolean showHelp = false;
        Boolean showVersion = false;

        for (Int32 index = 0; index < arguments.Length; index++)
        {
            String argument = arguments[index];

            if (String.Equals(argument, "--http", StringComparison.OrdinalIgnoreCase))
            {
                useHttp = true;
                continue;
            }

            if (String.Equals(argument, "--stdio", StringComparison.OrdinalIgnoreCase))
            {
                useHttp = false;
                continue;
            }

            if (String.Equals(argument, "--host", StringComparison.OrdinalIgnoreCase))
            {
                host = ReadRequiredValue(arguments, ref index, "--host");
                continue;
            }

            if (String.Equals(argument, "--port", StringComparison.OrdinalIgnoreCase))
            {
                String portText = ReadRequiredValue(arguments, ref index, "--port");
                if (!Int32.TryParse(portText, out Int32 parsedPort) || parsedPort < 1 || parsedPort > 65535)
                {
                    throw new ArgumentException($"Invalid port value: {portText}");
                }

                port = parsedPort;
                continue;
            }

            if (String.Equals(argument, "--data", StringComparison.OrdinalIgnoreCase))
            {
                dataPath = ReadRequiredValue(arguments, ref index, "--data");
                continue;
            }

            if (String.Equals(argument, "--token", StringComparison.OrdinalIgnoreCase))
            {
                authToken = ReadRequiredValue(arguments, ref index, "--token");
                continue;
            }

            if (String.Equals(argument, "--help", StringComparison.OrdinalIgnoreCase)
                || String.Equals(argument, "-h", StringComparison.OrdinalIgnoreCase))
            {
                showHelp = true;
                continue;
            }

            if (String.Equals(argument, "--version", StringComparison.OrdinalIgnoreCase)
                || String.Equals(argument, "-v", StringComparison.OrdinalIgnoreCase))
            {
                showVersion = true;
                continue;
            }

            throw new ArgumentException($"Unknown argument: {argument}");
        }

        String resolvedPath = String.IsNullOrWhiteSpace(dataPath)
            ? ResolveDefaultDataPath()
            : Path.GetFullPath(dataPath.Trim());

        String? normalizedToken = String.IsNullOrWhiteSpace(authToken)
            ? null
            : authToken.Trim();

        return new ServerOptions
        {
            UseHttp = useHttp,
            Host = host,
            Port = port,
            DataFilePath = resolvedPath,
            AuthToken = normalizedToken,
            ShowHelp = showHelp,
            ShowVersion = showVersion
        };
    }

    public static String ResolveDefaultDataPath()
    {
        String baseDirectory;
        if (OperatingSystem.IsWindows())
        {
            String localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            baseDirectory = String.IsNullOrWhiteSpace(localAppData)
                ? AppContext.BaseDirectory
                : localAppData;
        }
        else
        {
            String? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!String.IsNullOrWhiteSpace(xdgDataHome))
            {
                baseDirectory = xdgDataHome;
            }
            else
            {
                String homeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                baseDirectory = Path.Combine(homeDirectory, ".local", "share");
            }
        }

        return Path.Combine(baseDirectory, "projects-mcp", "state.json");
    }

    public static String GetHelpText()
    {
        return String.Join(
            Environment.NewLine,
            [
                "projects-mcp 1.0.0",
                "Local MCP server for shared multi-agent project state and semaphore coordination.",
                String.Empty,
                "Usage:",
                "  projects-mcp [options]",
                String.Empty,
                "Options:",
                "  --stdio               Run MCP over standard input/output (default)",
                "  --http                Run MCP over local HTTP (/mcp and /health)",
                "  --host <address>      HTTP bind address (default: 127.0.0.1)",
                "  --port <number>       HTTP bind port (default: 3847)",
                "  --data <path>         Path to persistent JSON state file",
                "  --token <secret>      Optional bearer token required in HTTP mode",
                "  -v, --version         Print version information",
                "  -h, --help            Print this help message",
                String.Empty,
                "Environment variables:",
                "  PROJECTS_MCP_DATA     Default state file path",
                "  PROJECTS_MCP_TOKEN    Default HTTP bearer token"
            ]);
    }

    private static String ReadRequiredValue(String[] arguments, ref Int32 index, String optionName)
    {
        if (index + 1 >= arguments.Length)
        {
            throw new ArgumentException($"Missing value for {optionName}.");
        }

        index++;
        return arguments[index];
    }
}
