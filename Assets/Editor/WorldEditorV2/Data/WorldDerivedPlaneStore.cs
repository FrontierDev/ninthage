using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    // Owns the shared page cache and temporary files for derived analysis planes.
    internal sealed class WorldDerivedPlaneStore : IDisposable
    {
        internal const int PAGE_BYTES = 65536;
        internal const int MAX_CACHE_BYTES = 128 * 1024 * 1024;
        private const long FREE_SPACE_RESERVE = 1024L * 1024 * 1024;

        private sealed class FilePlane
        {
            internal readonly FileStream Stream;
            internal readonly long Length;
            internal FilePlane(FileStream stream, long length) { Stream = stream; Length = length; }
        }

        private sealed class Page
        {
            internal readonly int Plane;
            internal readonly long Index;
            internal readonly byte[] Bytes = new byte[PAGE_BYTES];
            internal bool Dirty;
            internal Page(int plane, long index) { Plane = plane; Index = index; }
        }

        private readonly string _directory;
        private readonly FileStream _lease;
        private readonly List<FilePlane> _planes = new();
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<(int, long), LinkedListNode<Page>> _pages = new();
        private readonly LinkedList<Page> _lru = new();
        private bool _disposed;
        internal long PayloadBytes { get; private set; }
        internal long CachedPageBytes => (long)_pages.Count * PAGE_BYTES;

        internal WorldDerivedPlaneStore(string directory)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Plane storage requires little-endian.");
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("A scratch directory is required.", nameof(directory));
            _directory = Path.GetFullPath(directory);
            var assets = Path.GetFullPath(Application.dataPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var target = _directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(target, assets, StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Plane scratch storage cannot be inside Assets.", nameof(directory));
            if (!Directory.Exists(_directory)) throw new DirectoryNotFoundException(_directory);
            _lease = new FileStream(Path.Combine(_directory, ".world-derived-plane.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }

        internal Plane<T> CreatePlane<T>(string name, int length) where T : unmanaged
        {
            EnsureOpen();
            var type = typeof(T);
            if (type != typeof(byte) && type != typeof(short) && type != typeof(ushort)
                && type != typeof(int) && type != typeof(uint) && type != typeof(long)
                && type != typeof(ulong) && type != typeof(float) && type != typeof(double))
                throw new NotSupportedException($"Unsupported plane element type: {type}.");
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A plane name is required.", nameof(name));
            foreach (var c in name)
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-'))
                    throw new ArgumentException("Plane names must contain only lowercase ASCII letters, digits, and hyphens.", nameof(name));
            if (_names.Contains(name)) throw new ArgumentException("A plane with this name already exists.", nameof(name));
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
            var size = Marshal.SizeOf<T>();
            var bytes = checked((long)length * size);
            var total = checked(PayloadBytes + bytes);
            if (new DriveInfo(Path.GetPathRoot(_directory)).AvailableFreeSpace < checked(bytes + FREE_SPACE_RESERVE))
                throw new IOException("Insufficient free space for the plane and reserve.");
            var path = Path.Combine(_directory, name + ".plane");
            FileStream stream = null;
            var created = false;
            var registered = false;
            var named = false;
            try
            {
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                created = true;
                stream.SetLength(bytes);
                var plane = new Plane<T>(this, _planes.Count, length, size, bytes);
                _planes.Add(new FilePlane(stream, bytes));
                registered = true;
                _names.Add(name);
                named = true;
                PayloadBytes = total;
                return plane;
            }
            catch
            {
                if (named) _names.Remove(name);
                if (registered) _planes.RemoveAt(_planes.Count - 1);
                stream?.Dispose();
                if (created) File.Delete(path);
                throw;
            }
        }

        private void EnsureOpen()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WorldDerivedPlaneStore));
        }

        private void WritePage(Page page)
        {
            if (!page.Dirty) return;
            var file = _planes[page.Plane];
            var offset = page.Index * PAGE_BYTES;
            file.Stream.Position = offset;
            file.Stream.Write(page.Bytes, 0, (int)Math.Min(PAGE_BYTES, file.Length - offset));
            page.Dirty = false;
        }

        private Page GetPage(int plane, long index)
        {
            var key = (plane, index);
            if (_pages.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value;
            }
            if (_pages.Count == MAX_CACHE_BYTES / PAGE_BYTES)
            {
                var victim = _lru.Last;
                WritePage(victim.Value);
                _pages.Remove((victim.Value.Plane, victim.Value.Index));
                _lru.RemoveLast();
            }
            var page = new Page(plane, index);
            var file = _planes[plane];
            var offset = index * PAGE_BYTES;
            var count = (int)Math.Min(PAGE_BYTES, file.Length - offset);
            file.Stream.Position = offset;
            var read = 0;
            while (read < count)
            {
                var amount = file.Stream.Read(page.Bytes, read, count - read);
                if (amount == 0) throw new EndOfStreamException("Plane file ended before its declared length.");
                read += amount;
            }
            node = _lru.AddFirst(page);
            _pages.Add(key, node);
            return page;
        }

        private void Read(int plane, long offset, Span<byte> destination)
        {
            while (!destination.IsEmpty)
            {
                var page = GetPage(plane, offset / PAGE_BYTES);
                var within = (int)(offset % PAGE_BYTES);
                var count = Math.Min(destination.Length, PAGE_BYTES - within);
                page.Bytes.AsSpan(within, count).CopyTo(destination);
                destination = destination.Slice(count);
                offset += count;
            }
        }

        private void Write(int plane, long offset, ReadOnlySpan<byte> source)
        {
            while (!source.IsEmpty)
            {
                var page = GetPage(plane, offset / PAGE_BYTES);
                var within = (int)(offset % PAGE_BYTES);
                var count = Math.Min(source.Length, PAGE_BYTES - within);
                source.Slice(0, count).CopyTo(page.Bytes.AsSpan(within, count));
                page.Dirty = true;
                source = source.Slice(count);
                offset += count;
            }
        }

        internal void Flush()
        {
            EnsureOpen();
            var dirty = new List<Page>();
            foreach (var page in _lru) if (page.Dirty) dirty.Add(page);
            dirty.Sort((a, b) => { var c = a.Plane.CompareTo(b.Plane); return c != 0 ? c : a.Index.CompareTo(b.Index); });
            foreach (var page in dirty) WritePage(page);
            foreach (var plane in _planes) plane.Stream.Flush(true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            Exception failure = null;
            try { Flush(); }
            catch (Exception error) { failure = error; }
            _disposed = true;
            foreach (var plane in _planes)
            {
                try { plane.Stream.Dispose(); }
                catch (Exception error) { failure ??= error; }
            }
            try { _lease.Dispose(); }
            catch (Exception error) { failure ??= error; }
            _pages.Clear(); _lru.Clear();
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        internal sealed class Plane<T> where T : unmanaged
        {
            private readonly WorldDerivedPlaneStore _owner;
            private readonly int _id, _size;
            internal int Length { get; }
            internal long PayloadBytes { get; }
            internal Plane(WorldDerivedPlaneStore owner, int id, int length, int size, long bytes)
            { _owner = owner; _id = id; Length = length; _size = size; PayloadBytes = bytes; }

            private void CheckRange(long start, long count, long length)
            {
                _owner.EnsureOpen();
                if (start < 0 || count < 0 || start > length || count > length - start)
                    throw new ArgumentOutOfRangeException(nameof(start), "Range exceeds its plane or array.");
            }

            internal T At(int index)
            {
                CheckRange(index, 1, Length);
                Span<byte> bytes = stackalloc byte[_size];
                _owner.Read(_id, (long)index * _size, bytes);
                return MemoryMarshal.Read<T>(bytes);
            }

            internal void Set(int index, T value)
            {
                CheckRange(index, 1, Length);
                Span<byte> bytes = stackalloc byte[_size];
                MemoryMarshal.Write(bytes, ref value);
                _owner.Write(_id, (long)index * _size, bytes);
            }

            internal void ReadInto(int start, T[] destination, int destinationOffset, int count)
            {
                if (destination == null) throw new ArgumentNullException(nameof(destination));
                CheckRange(start, count, Length);
                CheckRange(destinationOffset, count, destination.Length);
                while (count > 0)
                {
                    var part = Math.Min(count, PAGE_BYTES / _size);
                    _owner.Read(_id, (long)start * _size, MemoryMarshal.AsBytes(destination.AsSpan(destinationOffset, part)));
                    start += part; destinationOffset += part; count -= part;
                }
            }

            internal void WriteFrom(int start, T[] source, int sourceOffset, int count)
            {
                if (source == null) throw new ArgumentNullException(nameof(source));
                CheckRange(start, count, Length);
                CheckRange(sourceOffset, count, source.Length);
                while (count > 0)
                {
                    var part = Math.Min(count, PAGE_BYTES / _size);
                    _owner.Write(_id, (long)start * _size, MemoryMarshal.AsBytes(source.AsSpan(sourceOffset, part)));
                    start += part; sourceOffset += part; count -= part;
                }
            }

            internal void ReadBytes(long byteOffset, byte[] destination, int destinationOffset, int count)
            {
                if (destination == null) throw new ArgumentNullException(nameof(destination));
                CheckRange(byteOffset, count, PayloadBytes);
                CheckRange(destinationOffset, count, destination.Length);
                _owner.Read(_id, byteOffset, destination.AsSpan(destinationOffset, count));
            }

            internal void WriteBytes(long byteOffset, byte[] source, int sourceOffset, int count)
            {
                if (source == null) throw new ArgumentNullException(nameof(source));
                CheckRange(byteOffset, count, PayloadBytes);
                CheckRange(sourceOffset, count, source.Length);
                _owner.Write(_id, byteOffset, source.AsSpan(sourceOffset, count));
            }
        }
    }
}
