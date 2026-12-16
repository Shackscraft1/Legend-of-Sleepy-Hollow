using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

public class SpringAudioManager : MonoBehaviour
{
    public static SpringAudioManager Instance { get; private set; }

    [Header("Music")]
    [SerializeField] AudioSource _musicSource;
    [SerializeField] AudioClip _backgroundMusic;
    [SerializeField, Range(0f, 100f)] float _musicVolume = 100f;

    [Header("Sound Effects")]
    [SerializeField, Range(0f, 100f)] float _effectsVolume = 100f;
    [SerializeField] AudioClip _springChargeLoop;
    [SerializeField] AudioClip[] _jumpSounds = new AudioClip[5];
    [SerializeField] AudioClip[] _landingSounds = new AudioClip[3];
    [SerializeField] AudioClip _boostReady;
    [SerializeField] AudioClip _collision;
    [SerializeField] AudioClip _countdownStart;
    [SerializeField] AudioClip _countdownTick;
    [SerializeField] AudioClip _countdownGo;
    [SerializeField] AudioClip _playerFinished;
    [SerializeField] AudioClip _victory;
    [SerializeField] AudioClip _raceIncomplete;
    [SerializeField] AudioClip _noPlayersFinished;

    [FormerlySerializedAs("_hazardRespawn")]
    [SerializeField] AudioClip _error;

    [SerializeField] AudioClip _sawSpinLoop;
    [SerializeField, Range(0f, 1f)] float _sawSpinVolumeMultiplier = 0.5f;

    [SerializeField, HideInInspector] AudioClip _jump;
    [SerializeField, HideInInspector] AudioClip _land;

    [Header("Playback")]
    [SerializeField, Range(0f, 1f)] float _spatialBlend;
    [SerializeField, Min(0f)] float _minimumCollisionSpeed = 1.5f;

    readonly Dictionary<ulong, AudioSource> _chargeLoops = new();
    readonly Dictionary<ulong, AudioSource> _sawLoops = new();
    readonly AudioSource[] _oneShots = new AudioSource[PlayerRoster.MaxMinigamePlayers * 3];
    int _nextVoice;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("A SpringAudioManager already exists in this scene.", this);
            enabled = false;
            return;
        }

        Instance = this;

        if (_musicSource == null)
            _musicSource = GetComponent<AudioSource>();

        if (_musicSource == null)
            _musicSource = gameObject.AddComponent<AudioSource>();

        _musicSource.playOnAwake = false;
        _musicSource.loop = true;
        _musicSource.volume = _musicVolume / 100f;
        for (int i = 0; i < _oneShots.Length; i++)
            _oneShots[i] = CreateSource("Pogo effect", transform, null, false);
    }

    void Start()
    {
        if (_backgroundMusic != null)
        {
            _musicSource.clip = _backgroundMusic;
            _musicSource.Play();
        }
    }

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    void Update()
    {
        if (_musicSource != null)
            _musicSource.volume = _musicVolume / 100f;

        UpdateLoopVolumes(_chargeLoops, 1f);
        UpdateLoopVolumes(_sawLoops, _sawSpinVolumeMultiplier);
    }

    void UpdateLoopVolumes(
        Dictionary<ulong, AudioSource> sources,
        float volumeMultiplier)
    {
        foreach (AudioSource source in sources.Values)
        {
            if (source != null)
            {
                source.volume =
                    (_effectsVolume / 100f) * volumeMultiplier;
            }
        }
    }

    public void SetChargeLoop(ulong playerId, Transform player, bool play)
    {
        if (!play)
        {
            StopLoop(_chargeLoops, playerId);
            return;
        }

        if (_springChargeLoop == null ||
            player == null ||
            _chargeLoops.ContainsKey(playerId))
        {
            return;
        }

        AudioSource source = CreateSource(
            "Spring Charge Loop",
            player,
            _springChargeLoop,
            true);

        _chargeLoops[playerId] = source;
        source.Play();
    }

    public void StopChargeLoop(ulong playerId)
    {
        SetChargeLoop(playerId, null, false);
    }

    public void SetSawSpinLoop(ulong sawId, Transform saw, bool play)
    {
        if (!play)
        {
            StopLoop(_sawLoops, sawId);
            return;
        }

        if (_sawSpinLoop == null ||
            saw == null ||
            _sawLoops.ContainsKey(sawId))
        {
            return;
        }

        AudioSource source = CreateSource(
            "Saw Spin Loop",
            saw,
            _sawSpinLoop,
            true);

        source.volume =
            (_effectsVolume / 100f) * _sawSpinVolumeMultiplier;

        _sawLoops[sawId] = source;
        source.Play();
    }

    void StopLoop(Dictionary<ulong, AudioSource> loops, ulong id)
    {
        if (!loops.TryGetValue(id, out AudioSource source))
            return;

        if (source != null)
            Destroy(source.gameObject);

        loops.Remove(id);
    }

    public int GetRandomJumpSoundIndex()
    {
        return PickRandomIndex(_jumpSounds);
    }

    public int GetRandomLandingSoundIndex()
    {
        return PickRandomIndex(_landingSounds);
    }

    public void PlayJump(Vector3 position, bool powered, int clipIndex = -1)
    {
        AudioClip clip = GetClipAt(_jumpSounds, clipIndex);

        if (clip == null)
            clip = PickRandom(_jumpSounds);

        if (clip == null)
            clip = _jump;

        // Lower pitch makes the powered jump sound deeper and longer.
        float pitch = powered ? 0.75f : 1f;

        PlayOneShot(clip, position, pitch);
    }

    public void PlayBoostReady(Vector3 position)
    {
        PlayOneShot(_boostReady, position);
    }

    public void PlayLand(Vector3 position, int clipIndex = -1)
    {
        AudioClip clip = GetClipAt(_landingSounds, clipIndex);

        if (clip == null)
            clip = PickRandom(_landingSounds);

        if (clip == null)
            clip = _land;

        PlayOneShot(clip, position);
    }

    public void PlayCollision(Vector3 position)
    {
        PlayOneShot(_collision, position);
    }

    public void PlayCountdownStart()
    {
        PlayOneShot(_countdownStart, transform.position, spatial: false);
    }

    public void PlayCountdownTick()
    {
        PlayOneShot(_countdownTick, transform.position, spatial: false);
    }

    public void PlayCountdownGo()
    {
        PlayOneShot(_countdownGo, transform.position, spatial: false);
    }

    public void PlayPlayerFinished(Vector3 position)
    {
        PlayOneShot(_playerFinished, position);
    }

    public void PlayVictory()
    {
        PlayOneShot(_victory, transform.position, spatial: false);
    }

    public void PlayRaceIncomplete()
    {
        PlayOneShot(_raceIncomplete, transform.position, spatial: false);
    }

    public void PlayNoPlayersFinished()
    {
        PlayOneShot(_noPlayersFinished, transform.position, spatial: false);
    }

    public void PlayError(Vector3 position)
    {
        PlayOneShot(_error, position);
    }

    public void PlayHazardRespawn(Vector3 position)
    {
        PlayError(position);
    }

    public bool IsCollisionLoudEnough(float relativeSpeed)
    {
        return relativeSpeed >= _minimumCollisionSpeed;
    }

    static int PickRandomIndex(AudioClip[] clips)
    {
        if (clips == null || clips.Length == 0)
            return -1;

        int validCount = 0;

        foreach (AudioClip clip in clips)
        {
            if (clip != null)
                validCount++;
        }

        if (validCount == 0)
            return -1;

        int choice = Random.Range(0, validCount);

        for (int i = 0; i < clips.Length; i++)
        {
            if (clips[i] == null)
                continue;

            if (choice == 0)
                return i;

            choice--;
        }

        return -1;
    }

    static AudioClip GetClipAt(AudioClip[] clips, int index)
    {
        return clips != null && index >= 0 && index < clips.Length
            ? clips[index]
            : null;
    }

    static AudioClip PickRandom(AudioClip[] clips)
    {
        return GetClipAt(clips, PickRandomIndex(clips));
    }

    AudioSource CreateSource(
        string objectName,
        Transform parent,
        AudioClip clip,
        bool loop)
    {
        GameObject soundObject = new GameObject(objectName);

        if (parent != null)
        {
            soundObject.transform.SetParent(parent, false);
            soundObject.transform.localPosition = Vector3.zero;
        }

        AudioSource source = soundObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = loop;
        source.clip = clip;
        source.volume = _effectsVolume / 100f;
        source.spatialBlend = _spatialBlend;
        source.dopplerLevel = 0f;

        return source;
    }

    void PlayOneShot(
        AudioClip clip,
        Vector3 position,
        float pitch = 1f,
        bool spatial = true)
    {
        if (clip == null)
            return;

        // Reuse idle voices; if all players trigger effects together, replace the
        // oldest one. Web Audio may not know the clip duration until decoding ends.
        int voice = _nextVoice;
        for (int i = 0; i < _oneShots.Length && _oneShots[voice].isPlaying; i++)
            voice = (voice + 1) % _oneShots.Length;
        _nextVoice = (voice + 1) % _oneShots.Length;
        AudioSource source = _oneShots[voice];
        source.clip = clip;
        source.volume = _effectsVolume / 100f;
        source.spatialBlend = spatial ? _spatialBlend : 0f;
        source.transform.position = position;
        source.pitch = pitch;
        source.Play();
    }
}