using enviro.Forms;
using enviro.Models;
using enviro.Services;

namespace enviro.Factories;

internal interface IActionFactory
{
    Form Create(EnvironmentalVariableType t);
}

internal interface IActionFactory<TModel> : IActionFactory
    where TModel : class
{
    Form Create(TModel model, EnvironmentalVariableType t);
}

internal class EntryFormFactory(IEnvService _env, ICorruptedPathService _corruption) : IActionFactory<EnvModel>
{
    public Form Create(EnvironmentalVariableType t) =>
        new CreateForm(_env.GetScope(t), _corruption);

    public Form Create(EnvModel model, EnvironmentalVariableType t) =>
        new EditForm(_env.GetScope(t), model, _corruption);
}
