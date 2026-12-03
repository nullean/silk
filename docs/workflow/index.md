# Workflow

A typical loop:

1. Write a suite with a few scenarios, including ones where the agent should do nothing.
2. `silk run` it. Read `report.md`: the evidence quoted for each criterion shows whether the judge understood your rubric.
3. Tighten the rubric or add a check, then `silk grade` the saved run to see the effect without spending agent calls.
4. Change the server or the skill, run again, and `silk compare` the two runs.
5. Put `silk run` and `silk compare --max-regression` in CI. See [In CI](ci.md).

- [Sandbox](sandbox.md): run the agent in a container.
- [In CI](ci.md): exit codes and gates.
- [GitHub Action](github-action.md): `uses: nullean/silk`.
