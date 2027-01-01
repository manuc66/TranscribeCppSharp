/* code-vad: pure-DSP streaming voice activity detector, 16 kHz mono PCM16.
 *
 * Input level (RMS): results do not depend on it from about -10 down to
 * -55 dBFS. Quieter than that, int16 rounding noise comes close enough to the
 * signal to change them; speech is still found at -72 dBFS. */
#ifndef CODE_VAD_H
#define CODE_VAD_H

#include <stddef.h>
#include <stdint.h>

#define CODE_VAD_SAMPLE_RATE 16000
#define CODE_VAD_FRAME_SAMPLES 160 /* 10 ms */

typedef struct code_vad code_vad;

/* Bytes needed for a caller-provided state buffer. */
size_t code_vad_state_size(void);

/* Build a detector in caller memory (aligned as for malloc). No heap use.
 * Returns NULL if mem is NULL, misaligned or too small. */
code_vad *code_vad_init(void *mem, size_t mem_size);

/* Heap convenience. Pair with code_vad_destroy; never destroy an init()ed one. */
code_vad *code_vad_create(void);
void code_vad_destroy(code_vad *vad);

/* Forget all signal history. */
void code_vad_reset(code_vad *vad);

/* Consume one frame. Returns speech probability in [0,1] and, if is_speech is
 * not NULL, stores the 0/1 decision. Causal; never allocates. */
float code_vad_push_frame(code_vad *vad,
                          const int16_t frame[CODE_VAD_FRAME_SAMPLES],
                          int *is_speech);

#endif
