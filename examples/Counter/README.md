# Counter Example

<p align="center">
  <img src="../../assets/counter.png" alt="The Counter example" width="645" />
</p>

A simple counter application demonstrating the basics of RazorConsole. This example shows how to:

- Create interactive buttons with focus management
- Handle click events
- Update component state
- Show the count in large Figlet digits whose color follows its sign
- Center a layout with `Flex`

## Running the Example

From the repository root:

```bash
dotnet run --project examples/Counter
```

Or from this directory:

```bash
dotnet run
```

## Features Demonstrated

- **Interactive Buttons**: three buttons (−, Reset, +) with keyboard navigation and mouse clicks; `+` is focused first
- **State Management**: the count updates in response to button presses
- **Styling**: the RazorConsole logo colors: a purple and blue title, blue for positive counts, red for negative ones, and purple for the focused button
- **Layout**: a centered column built with `Flex`

## Key Components Used

- `Flex` - Centered column and the row of buttons
- `Figlet` - Large digits for the count
- `TextButton` - Interactive button with focus states
- `Markup` - The two-tone title, subtitle and key hints

## Code Structure

- `Counter.razor` - The main component with counter logic
- `Program.cs` - Application entry point
- `Counter.csproj` - Project configuration using Microsoft.NET.Sdk.Razor
