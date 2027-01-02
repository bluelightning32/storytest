using System;
using System.Collections.Generic;

using Vintagestory.API.MathTools;
using Vintagestory.Common.Database;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <c>SQLiteDbConnectionv2</c>
/// (<see cref="IGameDbConnection"/>) inside
/// <see cref="FakeServerSystemLoadAndSaveGame"/>.</para>
///
/// <para>Required whenever <see cref="FakeServerSystemLoadAndSaveGame"/> is
/// active: <see cref="FakeServerSystemLoadAndSaveGame"/> installs this
/// connection unconditionally, so users cannot select the real SQLite database
/// through <see cref="ServerOptions"/>. Using the real SQLite connection would
/// fail when <c>VintagestoryData/Saves/</c> does not exist or mutate a real
/// <c>default.vcdbs</c> file across runs.</para>
///
/// <para>Stores savegame blobs, chunks, map chunks, map regions, and player
/// data in isolated per-<see cref="TestServer"/> dictionaries with no SQLite
/// files on disk while preserving full save/unload/reload round-trips (verified
/// by <c>BlockAccess.ReloadChunk</c>).</para>
/// </summary>
public class FakeGameDbConnection : IGameDbConnection {
  private readonly Dictionary<ulong, byte[]> _chunks = [];
  private readonly Dictionary<ulong, byte[]> _mapChunks = [];
  private readonly Dictionary<ulong, byte[]> _mapRegions = [];
  private readonly Dictionary<ulong, byte[]> _stageChunks = [];
  private readonly Dictionary<ulong, byte[]> _stageMapChunks = [];
  private readonly Dictionary<ulong, byte[]> _stageMapRegions = [];
  private readonly Dictionary<string, byte[]> _playerData = [];
  private byte[] _gameData = null;

  public bool IsReadOnly => false;

  public bool ChunkExists(ulong position) {
    return _chunks.ContainsKey(position);
  }

  public void CreateBackup(string backupFilename) {
    throw new NotImplementedException();
  }

  public void BackupPartial(string backupFileName, Vec2i start, Vec2i end,
                            int mapSizeYinChunks) {
    throw new NotImplementedException();
  }

  public void DeleteChunks(IEnumerable<ChunkPos> chunkpositions) {
    foreach (ChunkPos pos in chunkpositions) {
      _chunks.Remove(pos.ToChunkIndex());
    }
  }

  public void DeleteMapChunks(IEnumerable<ChunkPos> chunkpositions) {
    foreach (ChunkPos pos in chunkpositions) {
      _mapChunks.Remove(pos.ToChunkIndex());
    }
  }

  public void DeleteMapRegions(IEnumerable<ChunkPos> chunkpositions) {
    foreach (ChunkPos pos in chunkpositions) {
      _mapRegions.Remove(pos.ToChunkIndex());
    }
  }

  public void Dispose() {
    _chunks.Clear();
    _mapChunks.Clear();
    _mapRegions.Clear();
    _stageChunks.Clear();
    _stageMapChunks.Clear();
    _stageMapRegions.Clear();
    _playerData.Clear();
    GC.SuppressFinalize(this);
  }

  public void ForAllChunks(Action<DbChunk> action) {
    foreach (KeyValuePair<ulong, byte[]> chunk in _chunks) {
      action(new DbChunk(ChunkPos.FromChunkIndex_saveGamev2(chunk.Key),
                         chunk.Value));
    }
  }

  public IEnumerable<DbChunk> GetAllChunks() {
    foreach (KeyValuePair<ulong, byte[]> chunk in _chunks) {
      yield return new DbChunk(ChunkPos.FromChunkIndex_saveGamev2(chunk.Key),
                               chunk.Value);
    }
  }

  public IEnumerable<DbChunk> GetAllMapChunks() {
    foreach (KeyValuePair<ulong, byte[]> mapChunk in _mapChunks) {
      yield return new DbChunk(ChunkPos.FromChunkIndex_saveGamev2(mapChunk.Key),
                               mapChunk.Value);
    }
  }

  public IEnumerable<DbChunk> GetAllMapRegions() {
    foreach (KeyValuePair<ulong, byte[]> mapRegion in _mapRegions) {
      yield return new DbChunk(
          ChunkPos.FromChunkIndex_saveGamev2(mapRegion.Key), mapRegion.Value);
    }
  }

  public byte[] GetChunk(ulong coord) {
    _chunks.TryGetValue(coord, out byte[] value);
    return value;
  }

  public byte[] GetGameData() { return _gameData; }

  public byte[] GetMapChunk(ulong coord) {
    _mapChunks.TryGetValue(coord, out byte[] value);
    return value;
  }

  public byte[] GetMapRegion(ulong coord) {
    _mapRegions.TryGetValue(coord, out byte[] value);
    return value;
  }

  public byte[] GetPlayerData(string playeruid) {
    _playerData.TryGetValue(playeruid, out byte[] value);
    return value;
  }

  public bool IntegrityCheck() { throw new NotImplementedException(); }

  public bool MapChunkExists(ulong position) {
    return _mapChunks.ContainsKey(position);
  }

  public bool MapRegionExists(ulong position) {
    return _mapRegions.ContainsKey(position);
  }

  public bool OpenOrCreate(string filename, ref string errorMessage,
                           bool requireWriteAccess, bool corruptionProtection,
                           bool doIntegrityCheck) {
    throw new NotImplementedException();
  }

  public bool QuickCorrectSaveGameVersionTest() {
    throw new NotImplementedException();
  }

  public void SetChunks(IEnumerable<DbChunk> chunks) {
    foreach (DbChunk chunk in chunks) {
      _chunks[chunk.Position.ToChunkIndex()] = chunk.Data;
    }
  }

  public void SetMapChunks(IEnumerable<DbChunk> mapchunks) {
    foreach (DbChunk chunk in mapchunks) {
      _mapChunks[chunk.Position.ToChunkIndex()] = chunk.Data;
    }
  }

  public void SetMapRegions(IEnumerable<DbChunk> mapregions) {
    foreach (DbChunk chunk in mapregions) {
      _mapRegions[chunk.Position.ToChunkIndex()] = chunk.Data;
    }
  }

  public byte[] GetStageChunk(ulong coord) {
    _stageChunks.TryGetValue(coord, out byte[] value);
    return value;
  }

  public byte[] GetStageMapChunk(ulong coord) {
    _stageMapChunks.TryGetValue(coord, out byte[] value);
    return value;
  }

  public byte[] GetStageMapRegion(ulong coord) {
    _stageMapRegions.TryGetValue(coord, out byte[] value);
    return value;
  }

  public void SetStageChunks(IEnumerable<DbChunk> chunks) {
    foreach (DbChunk chunk in chunks) {
      _stageChunks[chunk.Position.ToChunkIndex()] = chunk.Data;
    }
  }

  public void SetStageMapChunks(IEnumerable<DbChunk> mapchunks) {
    foreach (DbChunk chunk in mapchunks) {
      ChunkPos pos = chunk.Position;
      pos.Y = 0;
      _stageMapChunks[pos.ToChunkIndex()] = chunk.Data;
    }
  }

  public void SetStageMapRegions(IEnumerable<DbChunk> mapregions) {
    foreach (DbChunk chunk in mapregions) {
      ChunkPos pos = chunk.Position;
      pos.Y = 0;
      _stageMapRegions[pos.ToChunkIndex()] = chunk.Data;
    }
  }

  public void MoveStageChunks() {
    foreach (KeyValuePair<ulong, byte[]> entry in _stageChunks) {
      _chunks[entry.Key] = entry.Value;
    }
    _stageChunks.Clear();
  }

  public void MoveStageMapChunks() {
    foreach (KeyValuePair<ulong, byte[]> entry in _stageMapChunks) {
      _mapChunks[entry.Key] = entry.Value;
    }
    _stageMapChunks.Clear();
  }

  public void MoveStageMapRegions() {
    foreach (KeyValuePair<ulong, byte[]> entry in _stageMapRegions) {
      _mapRegions[entry.Key] = entry.Value;
    }
    _stageMapRegions.Clear();
  }

  public void ClearStageData() {
    _stageChunks.Clear();
    _stageMapChunks.Clear();
    _stageMapRegions.Clear();
  }

  public void SetPlayerData(string playeruid, byte[] data) {
    if (data == null) {
      _playerData.Remove(playeruid);
      return;
    }
    _playerData[playeruid] = data;
  }

  public event Action GameSaved;

  public void StoreGameData(byte[] data) {
    _gameData = data;
    GameSaved?.Invoke();
  }

  public void UpgradeToWriteAccess() { throw new NotImplementedException(); }

  public void Vacuum() { throw new NotImplementedException(); }
}
