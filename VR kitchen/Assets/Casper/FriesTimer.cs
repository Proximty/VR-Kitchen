using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Starts a fry countdown as soon as the basket and oil triggers overlap.
/// Can be attached to either the FryBasket GameObject or the Oil GameObject.
/// </summary>
public class FriesTimer : MonoBehaviour
{
    [Header("Tags")]
    [Tooltip("Tag on the oil trigger collider.")]
    [SerializeField] private string oilTag = "Oil";
    [Tooltip("Tag on the fry basket GameObject.")]
    [SerializeField] private string fryBasketTag = "Frybasket";

    [Header("Timer Settings")]
    [Tooltip("Time in seconds required to finish frying.")]
    [SerializeField] private float fryDuration = 8f;
    [Tooltip("If true, the timer only starts when the basket has fries in it.")]
    [SerializeField] private bool requireFilledBasket = true;
    [Tooltip("If true, removing the basket from the oil early resets the timer instead of pausing.")]
    [SerializeField] private bool resetWhenRemovedEarly = false;

    [Header("References (Optional)")]
    [Tooltip("Optional reference to the FryBasket. Auto-detected when placed on the basket or via trigger.")]
    [SerializeField] private FryBasket fryBasket;

    [Header("Audio (Optional)")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip fryingLoopClip;
    [SerializeField] private AudioClip timerDoneClip;

    [Header("Events")]
    public UnityEvent onFryStarted;
    public UnityEvent<float> onProgressChanged;
    public UnityEvent onTimerFinished;

    private readonly HashSet<Collider> activeTriggers = new HashSet<Collider>();
    private FryBasket attachedBasket;
    private FryBasket activeBasket;
    private float remainingTime;
    private bool isRunning;
    private bool isFinished;
    private bool isPlayingFryingLoop;

    public float TimeRemaining => remainingTime;
    public float Progress => fryDuration > 0f ? Mathf.Clamp01(1f - (remainingTime / fryDuration)) : 1f;
    public bool IsRunning => isRunning;
    public bool IsFinished => isFinished;

    private void Awake()
    {
        attachedBasket = fryBasket != null ? fryBasket : GetComponentInParent<FryBasket>();
        remainingTime = fryDuration;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!TryResolveTargetBasket(other, out FryBasket targetBasket)) return;

        activeTriggers.Add(other);

        if (requireFilledBasket && (targetBasket == null || !targetBasket.IsFilled))
        {
            return;
        }

        // Start a fresh batch if this basket is uncooked after a previous batch finished.
        if (isFinished && (targetBasket == null || !targetBasket.IsCooked))
        {
            ResetTimer();
        }

        if (isFinished || (targetBasket != null && targetBasket.IsCooked))
        {
            return;
        }

        activeBasket = targetBasket;

        if (!isRunning)
        {
            StartTimer();
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (!activeTriggers.Remove(other)) return;
        if (activeTriggers.Count > 0) return;

        StopFryingAudio();

        if (!isRunning) return;

        isRunning = false;
        if (resetWhenRemovedEarly)
        {
            remainingTime = fryDuration;
            onProgressChanged?.Invoke(0f);
        }
    }

    private void Update()
    {
        if (!isRunning) return;

        remainingTime -= Time.deltaTime;
        if (remainingTime <= 0f)
        {
            FinishTimer();
            return;
        }

        onProgressChanged?.Invoke(Progress);
    }

    /// <summary>
    /// Resets the fry timer back to the full duration.
    /// </summary>
    public void ResetTimer()
    {
        isRunning = false;
        isFinished = false;
        remainingTime = fryDuration;
        StopFryingAudio();
        onProgressChanged?.Invoke(0f);
    }

    private bool TryResolveTargetBasket(Collider other, out FryBasket targetBasket)
    {
        bool isOnBasket = attachedBasket != null || CompareTag(fryBasketTag);

        if (isOnBasket)
        {
            if (other.CompareTag(oilTag))
            {
                targetBasket = attachedBasket;
                return true;
            }

            targetBasket = null;
            return false;
        }

        if (other.CompareTag(fryBasketTag))
        {
            targetBasket = other.GetComponentInParent<FryBasket>();
            return true;
        }

        targetBasket = null;
        return false;
    }

    private void StartTimer()
    {
        if (remainingTime <= 0f)
        {
            remainingTime = fryDuration;
        }

        isRunning = true;
        StartFryingAudio();
        onFryStarted?.Invoke();
    }

    private void FinishTimer()
    {
        remainingTime = 0f;
        isRunning = false;
        isFinished = true;

        onProgressChanged?.Invoke(1f);
        StopFryingAudio();

        if (audioSource != null && timerDoneClip != null)
        {
            audioSource.PlayOneShot(timerDoneClip);
        }

        if (activeBasket != null)
        {
            activeBasket.MarkCooked();
        }

        onTimerFinished?.Invoke();
    }

    private void StartFryingAudio()
    {
        if (audioSource == null || fryingLoopClip == null) return;

        audioSource.clip = fryingLoopClip;
        audioSource.loop = true;
        audioSource.Play();
        isPlayingFryingLoop = true;
    }

    private void StopFryingAudio()
    {
        if (!isPlayingFryingLoop || audioSource == null) return;

        audioSource.Stop();
        isPlayingFryingLoop = false;
    }
}
