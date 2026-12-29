# Contributing

The most useful thing you can send is a report that goes wrong. [Open an issue](https://github.com/zawad-monsur/samesum/issues/new/choose) with the `.rpt` and Crystal's PDF of it. Issues are public, so take out private data first.

## Code

Open an issue before you write code, so we can agree on the change first.

[HANDOFF.md](HANDOFF.md) explains how to build samesum, where things are and what is still open. In short, with the .NET 10 SDK and Node 22 or later:

```
cd web && npm ci && npm run build && cd ..
dotnet test Samesum.slnx
dotnet run --project src/Samesum.App -- serve
```

Three rules matter more than style:

- A changed or missing figure is the worst bug here. When something may be wrong, warn.
- Every fix comes with a test that fails without it.
- Never commit `.rpt` files, printed reports or rows from a real company. Make up the data.

After a change to the comparison, damage some figures, dates and times on purpose and make sure none of them passes.
