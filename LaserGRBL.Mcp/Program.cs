using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.Serialization;
using LaserGRBL.DeviceProfiles;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string ProfileFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LaserGRBL Device Profiles", "DeviceProfiles");

    private static int Main()
    {
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            try
            {
                using var request = JsonDocument.Parse(line);
                JsonElement root = request.RootElement;
                if (!root.TryGetProperty("id", out JsonElement id))
                    continue;

                string method = RequiredString(root, "method");
                object result = method switch
                {
                    "initialize" => new
                    {
                        protocolVersion = "2024-11-05",
                        capabilities = new { tools = new { listChanged = false } },
                        serverInfo = new { name = "lasergrbl-profiles", version = "1.0.0" }
                    },
                    "ping" => new { },
                    "tools/list" => new { tools = Tools },
                    "tools/call" => Call(root.GetProperty("params")),
                    _ => throw new InvalidDataException("Tundmatu MCP-meetod: " + method)
                };
                Reply(new { jsonrpc = "2.0", id, result });
            }
            catch (Exception error) when (error is JsonException or SerializationException or InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException or OverflowException)
            {
                try
                {
                    using var request = JsonDocument.Parse(line);
                    if (request.RootElement.TryGetProperty("id", out JsonElement id))
                        Reply(new { jsonrpc = "2.0", id, error = new { code = -32602, message = error.Message } });
                }
                catch (JsonException)
                {
                    Reply(new { jsonrpc = "2.0", id = (object)null, error = new { code = -32700, message = "Vigane JSON." } });
                }
            }
        }
        return 0;
    }

    private static void Reply(object response) => Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));

    private static object Call(JsonElement parameters)
    {
        string name = RequiredString(parameters, "name");
        JsonElement args = parameters.TryGetProperty("arguments", out JsonElement supplied) ? supplied : default;
        object value = name switch
        {
            "list_profiles" => ListProfiles(),
            "inspect_gcode" => Inspect(args),
            "export_gcode" => Export(args),
            "generate_test_pattern" => Pattern(args),
            _ => throw new InvalidDataException("Tundmatu tööriist: " + name)
        };
        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(value, JsonOptions) } } };
    }

    private static object ListProfiles()
    {
        var profiles = new List<DeviceProfile> { DeviceProfile.CreateCv01() };
        if (Directory.Exists(ProfileFolder))
            foreach (string path in Directory.EnumerateFiles(ProfileFolder, "device-*.json"))
                profiles.Add(DeviceProfile.Read(path));
        return profiles.Select(profile => new { profile.Name, profile.Width, profile.Height,
            profile.MinPower, profile.MaxPower, profile.Extension }).ToArray();
    }

    private static DeviceProfile FindProfile(JsonElement args)
    {
        string name = RequiredString(args, "profileName");
        if (name == "Creality CV-01")
            return DeviceProfile.CreateCv01();
        if (Directory.Exists(ProfileFolder))
            foreach (string path in Directory.EnumerateFiles(ProfileFolder, "device-*.json"))
            {
                DeviceProfile profile = DeviceProfile.Read(path);
                if (string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase))
                    return profile;
            }
        throw new InvalidDataException("Seadmeprofiili ei leitud: " + name);
    }

    private static object Inspect(JsonElement args)
    {
        DeviceProfile profile = FindProfile(args);
        string path = ExistingInput(args);
        int sourceMax = RequiredInt(args, "sourceMax");
        var job = ProfileExporter.Create(profile, new[] { new ExportLayer
        {
            Lines = File.ReadLines(path),
            ApplyOverscan = OptionalBool(args, "overscan")
        } }, sourceMax, false, false);
        return Describe(profile, job);
    }

    private static object Export(JsonElement args)
    {
        DeviceProfile profile = FindProfile(args);
        string path = ExistingInput(args);
        int sourceMax = RequiredInt(args, "sourceMax");
        bool frame = OptionalBool(args, "frame");
        bool pause = OptionalBool(args, "pause");
        var job = ProfileExporter.Create(profile, new[] { new ExportLayer
        {
            Lines = File.ReadLines(path),
            ApplyOverscan = OptionalBool(args, "overscan"),
            Passes = OptionalInt(args, "passes", 1)
        } }, sourceMax, frame, pause);
        return Save(args, profile, job);
    }

    private static object Pattern(JsonElement args)
    {
        DeviceProfile profile = FindProfile(args);
        string pattern = RequiredString(args, "pattern");
        int sourceMax = profile.MaxPower;
        var job = ProfileExporter.Create(profile, new[] { new ExportLayer
        {
            Lines = JobPatterns.Generate(pattern, profile.Width, profile.Height, sourceMax, profile.WorkFeed)
        } }, sourceMax, false, false);
        return Save(args, profile, job);
    }

    private static object Save(JsonElement args, DeviceProfile profile, ExportedJob job)
    {
        string path = Path.GetFullPath(RequiredString(args, "outputPath"));
        if (!string.Equals(Path.GetExtension(path), profile.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Väljundfaili laiend peab olema " + profile.Extension);
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new DirectoryNotFoundException("Väljundkausta ei leitud.");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(job.Bytes);
            stream.Flush(true);
        }
        return new { path, sha256 = Convert.ToHexString(SHA256.HashData(job.Bytes)).ToLowerInvariant(),
            program = Describe(profile, job) };
    }

    private static object Describe(DeviceProfile profile, ExportedJob job)
    {
        var active = job.Moves.Where(move => move.Power > 0).ToArray();
        return new { profile = profile.Name, moves = job.Moves.Count, activeMoves = active.Length,
            minX = job.Moves.Min(move => move.X), maxX = job.Moves.Max(move => move.X),
            minY = job.Moves.Min(move => move.Y), maxY = job.Moves.Max(move => move.Y),
            bytes = job.Bytes.Length };
    }

    private static string ExistingInput(JsonElement args)
    {
        string path = Path.GetFullPath(RequiredString(args, "sourcePath"));
        if (!File.Exists(path) || new FileInfo(path).Length > 32_000_000)
            throw new InvalidDataException("Lähtefail puudub või on liiga suur.");
        return path;
    }

    private static string RequiredString(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out JsonElement element) ||
            element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            throw new InvalidDataException("Puuduv tekstiväli: " + key);
        return element.GetString()!;
    }

    private static int RequiredInt(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out JsonElement element) ||
            element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int number))
            throw new InvalidDataException("Puuduv täisarv: " + key);
        return number;
    }

    private static int OptionalInt(JsonElement value, string key, int fallback) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out _) ? RequiredInt(value, key) : fallback;

    private static bool OptionalBool(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out JsonElement element))
            return false;
        if (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False)
            throw new InvalidDataException("Tõeväärtus peab olema true või false: " + key);
        return element.GetBoolean();
    }

    private static readonly object[] Tools =
    {
        Tool("list_profiles", "Loetleb seadmeprofiilid.", new { type = "object", properties = new { } }),
        Tool("inspect_gcode", "Valideerib GRBL G-koodi ja tagastab mõõdud.",
            new { type = "object", properties = new { profileName = StringField(), sourcePath = StringField(),
                sourceMax = IntegerField(), overscan = BooleanField() }, required = new[] { "profileName", "sourcePath", "sourceMax" } }),
        Tool("export_gcode", "Loob kontrollitud G-koodi uue failina. Ei kirjuta olemasolevat faili üle.",
            new { type = "object", properties = new { profileName = StringField(), sourcePath = StringField(),
                outputPath = StringField(), sourceMax = IntegerField(), overscan = BooleanField(),
                frame = BooleanField(), pause = BooleanField(), passes = IntegerField() },
                required = new[] { "profileName", "sourcePath", "outputPath", "sourceMax" } }),
        Tool("generate_test_pattern", "Loob joonlaua või kalibreerimistesti uue G-koodi failina.",
            new { type = "object", properties = new { profileName = StringField(), pattern = StringField(),
                outputPath = StringField() }, required = new[] { "profileName", "pattern", "outputPath" } })
    };

    private static object Tool(string name, string description, object inputSchema) => new { name, description, inputSchema };
    private static object StringField() => new { type = "string" };
    private static object IntegerField() => new { type = "integer" };
    private static object BooleanField() => new { type = "boolean" };
}
