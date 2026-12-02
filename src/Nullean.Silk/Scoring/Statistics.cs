// The randomization test is ported from nullean/judy (src/Nullean.Judy/Comparing/Comparison.cs); see DECISIONS.md.
namespace Nullean.Silk.Scoring;

/// <summary>The statistics silk reports over repeated trials.</summary>
public static class Statistics
{
	/// <summary>
	/// The probability that at least one of <paramref name="k"/> trials drawn without replacement from <paramref name="n"/> trials,
	/// <paramref name="c"/> of which passed, passes (the unbiased pass@k estimator). With k = n this is simply "any trial passed".
	/// </summary>
	/// <param name="n">Trials run.</param>
	/// <param name="c">Trials that passed.</param>
	/// <param name="k">How many attempts the agent gets.</param>
	public static double PassAtK(int n, int c, int k)
	{
		Check(n, c, k);
		if (n - c < k)
			return 1;
		var allFail = 1.0;
		for (var i = 0; i < k; i++)
			allFail *= (double)(n - c - i) / (n - i);
		return 1 - allFail;
	}

	/// <summary>
	/// The probability that all of <paramref name="k"/> trials drawn without replacement pass: pass^k, the measure of reliability.
	/// With k = n this is "every trial passed".
	/// </summary>
	/// <param name="n">Trials run.</param>
	/// <param name="c">Trials that passed.</param>
	/// <param name="k">How many attempts must all pass.</param>
	public static double PassHatK(int n, int c, int k)
	{
		Check(n, c, k);
		var all = 1.0; // when c < k a factor reaches zero, so the product is zero without a special case
		for (var i = 0; i < k; i++)
			all *= (double)(c - i) / (n - i);
		return all;
	}

	/// <summary>The Wilson score interval for a proportion, which stays inside [0, 1] and is sane for small samples.</summary>
	/// <param name="passes">Successes.</param>
	/// <param name="n">Samples.</param>
	/// <param name="z">The normal quantile; 1.96 for 95%.</param>
	public static (double Low, double High) Wilson(int passes, int n, double z = 1.96)
	{
		if (n <= 0 || passes < 0 || passes > n)
			throw new ArgumentOutOfRangeException(nameof(passes), "need 0 <= passes <= n and n > 0.");
		var p = (double)passes / n;
		var z2 = z * z;
		var denominator = 1 + (z2 / n);
		var centre = (p + (z2 / (2 * n))) / denominator;
		var margin = z * Math.Sqrt((p * (1 - p) / n) + (z2 / (4.0 * n * n))) / denominator;
		return (Math.Max(0, centre - margin), Math.Min(1, centre + margin));
	}

	/// <summary>
	/// Two-sided paired randomization (sign-flip) test of the mean of <paramref name="deltas"/> against zero. With up to
	/// 16 pairs every sign pattern is tried; with more, <paramref name="iterations"/> random ones from a fixed seed, so
	/// the answer is the same on every run.
	/// </summary>
	/// <param name="deltas">The per-pair differences.</param>
	/// <param name="iterations">How many random sign patterns to try beyond 16 pairs.</param>
	public static double RandomizationTest(IReadOnlyList<double> deltas, int iterations = 10_000)
	{
		var n = deltas.Count;
		var observed = Math.Abs(deltas.Sum());
		if (n == 0 || (observed <= 1e-12 && deltas.All(d => Math.Abs(d) <= 1e-12)))
			return 1;

		var atLeast = 0L;
		if (n <= 16)
		{
			var total = 1L << n;
			for (long mask = 0; mask < total; mask++)
			{
				var sum = 0.0;
				for (var i = 0; i < n; i++)
					sum += ((mask >> i) & 1) == 1 ? -deltas[i] : deltas[i];
				if (Math.Abs(sum) >= observed - 1e-12)
					atLeast++;
			}

			return (double)atLeast / total;
		}

		ulong state = 0x9E3779B97F4A7C15;
		for (var it = 0; it < iterations; it++)
		{
			var sum = 0.0;
			ulong bits = 0;
			for (var i = 0; i < n; i++)
			{
				if (i % 64 == 0)
				{
					state ^= state << 13;
					state ^= state >> 7;
					state ^= state << 17;
					bits = state;
				}

				sum += ((bits >> (i % 64)) & 1) == 1 ? -deltas[i] : deltas[i];
			}

			if (Math.Abs(sum) >= observed - 1e-12)
				atLeast++;
		}

		// count the observed arrangement itself, so the estimate is never zero
		return (double)(atLeast + 1) / (iterations + 1);
	}

	private static void Check(int n, int c, int k)
	{
		if (n <= 0 || c < 0 || c > n || k < 1 || k > n)
			throw new ArgumentOutOfRangeException(nameof(k), "need n > 0, 0 <= c <= n and 1 <= k <= n.");
	}
}
