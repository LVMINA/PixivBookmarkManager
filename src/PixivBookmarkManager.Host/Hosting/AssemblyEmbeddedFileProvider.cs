using System.IO;
using System.Reflection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace PixivBookmarkManager.Host.Hosting;

/// <summary>
/// Lightweight embedded resource file provider backed directly by Assembly manifest streams.
/// Avoids external package dependencies while serving embedded Vite wwwroot assets cleanly.
/// </summary>
public sealed class AssemblyEmbeddedFileProvider : IFileProvider
{
    private readonly Assembly _assembly;
    private readonly string _prefix;
    private readonly Dictionary<string, (string ResourceName, long Length)> _resourceMap;
    private readonly DateTimeOffset _lastModified;

    public AssemblyEmbeddedFileProvider(Assembly assembly, string prefix = "wwwroot")
    {
        _assembly = assembly;
        _prefix = prefix.Trim('/');
        _lastModified = DateTimeOffset.UtcNow;

        _resourceMap = new Dictionary<string, (string ResourceName, long Length)>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var normalized = name.Replace('\\', '/');
            if (normalized.StartsWith(_prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                var relPath = normalized[(_prefix.Length + 1)..];
                long length = 0;
                using (var stream = assembly.GetManifestResourceStream(name))
                {
                    length = stream?.Length ?? 0;
                }
                _resourceMap[relPath] = (name, length);
            }
        }
    }

    public bool HasAnyFiles => _resourceMap.Count > 0;

    public IFileInfo GetFileInfo(string subpath)
    {
        var normalized = subpath.TrimStart('/').Replace('\\', '/');
        if (string.IsNullOrEmpty(normalized))
        {
            return new NotFoundFileInfo(subpath);
        }

        if (!_resourceMap.TryGetValue(normalized, out var entry))
        {
            return new NotFoundFileInfo(subpath);
        }

        return new EmbeddedResourceFileInfo(
            _assembly,
            entry.ResourceName,
            Path.GetFileName(normalized),
            entry.Length,
            _lastModified);
    }

    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    private sealed class EmbeddedResourceFileInfo(
        Assembly assembly,
        string resourceName,
        string fileName,
        long length,
        DateTimeOffset lastModified) : IFileInfo
    {
        public bool Exists => true;
        public long Length => length;
        public string? PhysicalPath => null;
        public string Name => fileName;
        public DateTimeOffset LastModified => lastModified;
        public bool IsDirectory => false;

        public Stream CreateReadStream()
        {
            return assembly.GetManifestResourceStream(resourceName)
                   ?? throw new FileNotFoundException($"Embedded resource '{resourceName}' not found.");
        }
    }
}
