/**
 * The new-order sound (kitchen-orders K5): two short tones made with the Web Audio API, so no audio file. Browsers
 * allow sound only after a tap, so the page creates the context when the person switches sound on.
 */
export function createChime(): AudioContext | null {
  const Context = globalThis.AudioContext ?? (globalThis as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext
  if (!Context) {
    return null
  }
  try {
    return new Context()
  } catch {
    return null
  }
}

export function playChime(context: AudioContext): void {
  void context.resume?.()
  const start = context.currentTime
  ;[880, 1320].forEach((frequency, index) => {
    const at = start + index * 0.18
    const tone = context.createOscillator()
    const volume = context.createGain()
    tone.type = 'sine'
    tone.frequency.value = frequency
    volume.gain.setValueAtTime(0.0001, at)
    volume.gain.exponentialRampToValueAtTime(0.3, at + 0.02)
    volume.gain.exponentialRampToValueAtTime(0.0001, at + 0.16)
    tone.connect(volume)
    volume.connect(context.destination)
    tone.start(at)
    tone.stop(at + 0.17)
  })
}

const soundKey = 'dispatch.orders.sound'

/** Whether this device had sound on (a per-device convenience: storage may be unavailable). */
export function soundWasOn(): boolean {
  try {
    return localStorage.getItem(soundKey) === 'on'
  } catch {
    return false
  }
}

export function rememberSound(on: boolean): void {
  try {
    localStorage.setItem(soundKey, on ? 'on' : 'off')
  } catch {
    // Not remembered: the person switches it on again next time.
  }
}
