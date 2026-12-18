# The skill specification rubric

What `silk lint --judge` rules on, one criterion at a time. Each is something a rule cannot settle: it needs reading. Under the
`## Criteria` heading, a line that starts with `- ` is a criterion; everything else is for people. A file with no such heading
takes every `- ` line. Replace the whole file with `--spec <file>`.

Sources, read on 2026-12-18:

- Agent Skills specification: https://agentskills.io/specification (the description says what a skill does and when to use it, with
  keywords that help an agent identify a task; instructions in the body; a body under 500 lines with detail in referenced files).
- Skill authoring best practices: https://platform.claude.com/docs/en/agents-and-tools/agent-skills/best-practices (a description in
  the third person; specific, with key terms; references one level deep from SKILL.md; consistent terminology).

## Criteria

- The description says what the skill does and also when to use it, with the situations or requests that should load it.
- The description is written in the third person, as in "Extracts text from PDF files", and not as "I can help you" or "You can use this".
- The description is specific: it names concrete tasks, formats or keywords an agent can match a request against, and is not vague, as in "Helps with documents".
- SKILL.md body gives instructions an agent can follow: steps, commands or examples it can act on, and not only background about the subject.
- Terminology is consistent: one name is used for each concept throughout SKILL.md.
- Material too long or too specialised for SKILL.md is moved into files that SKILL.md points to, and every file it points to is linked straight from SKILL.md and not through another file.
