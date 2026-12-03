# Contributing

Thanks for your interest in StoreBilling.

1. Open an issue first for a large change, so we can agree on the approach.
2. Fork the repo and create a branch from `main`.
3. Add tests for every change in behavior.
4. Run the same checks as CI before you push:

   ```bash
   dotnet build StoreBilling.slnx -c Release
   dotnet format StoreBilling.slnx --verify-no-changes --severity warn
   dotnet test StoreBilling.slnx -c Release
   ```

5. Open a pull request into `main`. Pull requests are merged with squash or rebase.

## Rules

- Never commit real store keys, receipts, purchase tokens or customer data. Test fixtures must be
  synthetic.
- Public API members need XML documentation.
- A change to the public API fails the build (rules RS0016 and RS0017) until you add the new
  members to the `PublicAPI.Unshipped.txt` file of that project. Use the code fix "Add to the
  public API" in your IDE, or copy the symbol from the error message. A release moves the lines
  to `PublicAPI.Shipped.txt`.
- Samples use neutral placeholders such as `com.example.app` and `premium_monthly`.
