#ifndef CV_L0_MATHX_H
#define CV_L0_MATHX_H

/* Power to dB, floored at -150 dB so silence stays finite. The floor is well
 * under int16 rounding noise per bin (about -125 dB), so it does not make
 * results depend on the input level. */
float cv_power_db(float power);
float cv_logistic(float x);
/* log(1 + max(llr, 0)): a likelihood ratio compressed to roughly 0..3. */
float cv_evidence(float llr);
/* How surely there is sound at all, 0..1: exactly 0 at llr <= 0, about a quarter at an
 * evidence of about 0.6. Quiet frames must not teach the statistics anything. */
float cv_presence(float llr);

#endif
