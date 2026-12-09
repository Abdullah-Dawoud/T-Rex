---
name: spec-driven-development
description: GitHub's Spec Kit workflow for building software from a written specification: constitution, specify, clarify, plan, tasks, analyse, implement.
license: MIT
---

# Spec-driven development (GitHub Spec Kit)

This is GitHub's Spec Kit method, installed with the command texts and document templates that make it work. The
command files are unmodified copies of `github/spec-kit` at commit `80556f5d4e9c12ae1d0ea99118ce8d28495245b3`, under the MIT
licence reproduced in `LICENSE`. This entry-point file is T-Rex's own: it says where the pieces are and in what order
they are used. The method itself is GitHub's, and its own description is `spec-driven.md`, beside this file.

## What is here

- `templates/commands/*.md`: one file per step, each written as the prompt GitHub ships for that step.
- `templates/*-template.md`: the document shapes the steps produce, including `spec-template.md`,
  `plan-template.md`, `tasks-template.md`, `constitution-template.md` and `checklist-template.md`.
- `spec-driven.md` and `README.md`: GitHub's own account of the method and of the CLI that normally drives it.
- `AGENTS.md`: the instructions GitHub gives an agent working inside the Spec Kit repository itself.

## The order of the steps

1. `constitution.md` records the standing rules the project will be judged against. It is written once and changed
   deliberately.
2. `specify.md` turns a request into a specification: what is being built, for whom, and the acceptance examples.
3. `clarify.md` resolves the questions the specification left open, before any plan is written.
4. `plan.md` turns the specification into a technical plan: the pieces, the order, the risks.
5. `tasks.md` breaks the plan into ordered, individually checkable tasks.
6. `analyze.md` checks the specification, plan and tasks against each other before work starts.
7. `implement.md` works the tasks, each one against its acceptance example.
8. `checklist.md` and `converge.md` are the follow-ups: a review checklist for a change, and a check that the
   implementation still matches the specification it came from.

The artefacts the steps write are `specs/<feature>/spec.md`, `plan.md`, `tasks.md` and the project `constitution.md`,
as the command files themselves name them.

## Running it without the CLI

Spec Kit normally installs these files into a project with its `specify` command. Here they are already in the skill
folder: read the command file for the step you are on and follow what it says, writing the artefact it names into the
project rather than into this folder.

## What this does not cover

- The `specify` CLI itself: scaffolding, `specify init`, presets, extensions, bundles and the workflow catalogues.
- The hosted integrations for individual agents and IDEs.
- Anything GitHub has changed since commit `80556f5d4e9c12ae1d0ea99118ce8d28495245b3`; these files are that commit.

## Attribution

Spec Kit is published by GitHub under the MIT licence. Copyright and licence text are in `LICENSE`, copied unmodified.
