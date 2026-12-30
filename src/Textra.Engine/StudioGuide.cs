namespace Textra.Engine;

public static class StudioGuide
{
    public static Project Create(string target, string language) =>
        ProjectTemplate.Create(target, "Textra", language == "es" ? "Guía práctica" : "Field guide",
            language: language, documentCode: "STUDIO-GUIDE", sample: true);

    internal static void Write(string root, string docs, bool es)
    {
        void Put(string path, string body) => Text.Write(Path.Combine(root, docs, path), body.Trim() + "\n");
        Text.Write(Path.Combine(root, "project.yml"), "name: Textra\nvariables:\n  product: Textra\nconditions: [workshop]\n");
        Text.Write(Path.Combine(root, "shared", "practice.md"), es
            ? "> [!TIP]\n> Esta copia es tuya. Abre otra desde la pantalla de bienvenida para empezar de nuevo.\n"
            : "> [!TIP]\n> This copy is yours to edit. Open another from the welcome screen for a fresh start.\n");
        Put("index.md", es ? """
            # Textra

            ## Guía práctica · Del primer párrafo a la entrega

            Escribe una instrucción, comprueba dónde se utiliza y genera una guía que puedas compartir.

            1. [Escribir un tema](01-write/index.md)
            2. [Reutilizar contenido](01-write/01-reuse.md)
            3. [Revisar y exportar](02-deliver.md)

            --8<-- "practice.md"
            """ : """
            # Textra

            ## Field guide · From first paragraph to delivery

            Write a short procedure, trace its references and produce a guide you can share.

            1. [Write a topic](01-write/index.md)
            2. [Reuse content](01-write/01-reuse.md)
            3. [Review and export](02-deliver.md)

            --8<-- "practice.md"
            """);
        Put("01-write/index.md", es ? """
            # Escribir un tema

            ## Probar el editor

            1. Cambia este paso por una instrucción para el lector.
            2. Selecciona una palabra y aplica **negrita**.
            3. Abre el esquema a la izquierda del documento y salta a la sección siguiente.

            ## Orientarse

            ![Del índice a la vista previa](../images/workspace.svg)

            | Panel | Para qué sirve |
            |---|---|
            | Índice | Ordenar los temas |
            | Editor | Escribir y dar formato |
            | Vista previa | Comprobar la entrega |

            Continúa con [contenido reutilizable](01-reuse.md).
            """ : """
            # Write a topic

            ## Try the editor

            1. Replace this step with an instruction for your reader.
            2. Select a word and make it **bold**.
            3. Select the Outline icon beside the document and jump to the next section.

            ## Find your way around

            ![From the index to the preview](../images/workspace.svg)

            | Pane | Purpose |
            |---|---|
            | Index | Organize your topics |
            | Editor | Write and format instructions |
            | Preview | Check the result |

            Continue with [reusable content](01-reuse.md).
            """);
        Put("images/workspace.svg", """
            <svg xmlns="http://www.w3.org/2000/svg" width="720" height="250" viewBox="0 0 720 250">
            <rect width="720" height="250" rx="14" fill="#192534"/>
            <rect x="16" y="38" width="158" height="196" rx="7" fill="#33465d"/>
            <rect x="190" y="38" width="300" height="196" rx="7" fill="#fff"/>
            <rect x="506" y="38" width="198" height="196" rx="7" fill="#e7edf5"/>
            <path stroke="#97abc1" stroke-width="8" d="M32 66h97M48 91h93M48 116h54M32 141h110M217 106h234M217 125h197M217 144h214M530 98h140M530 115h118"/>
            <path stroke="#dc2948" stroke-width="13" d="M217 71h126M530 69h90M32 166h95"/>
            <path fill="#588a91" d="M217 168h125v40H217zM530 135h145v73H530z"/>
            </svg>
            """);
        Put("01-write/01-reuse.md", es ? """
            # Reutilizar contenido

            ## Variables

            Abre el código Markdown. El nombre **{{product}}** procede de las variables del proyecto.

            ## Fragmentos

            Este consejo también aparece en la portada. Edítalo en el panel de contenido compartido.

            --8<-- "practice.md"

            <!-- if: workshop -->
            La condición *workshop* muestra este ejercicio. Desactívala y comprueba la vista previa.
            <!-- end if -->

            Consulta la [figura](../images/workspace.svg) y vuelve al [tema anterior](index.md).
            """ : """
            # Reuse content

            ## Variables

            Switch to Markdown. The name **{{product}}** comes from a project variable.

            ## Snippets

            The same tip appears on the cover. Edit it in the shared content panel.

            --8<-- "practice.md"

            <!-- if: workshop -->
            The *workshop* condition includes this exercise. Disable it and check the preview.
            <!-- end if -->

            See the [figure](../images/workspace.svg) or return to [the previous topic](index.md).
            """);
        Put("02-deliver.md", (es ? """
            # Revisar y exportar

            ## Antes de entregar

            Abre Problemas con **Ctrl+J**. Cambia el destino de [este enlace](index.md) por un archivo inexistente y luego corrígelo.

            ## Generar los archivos

            Abre Exportar en el menú del manual. Prueba la vista previa y genera un PDF y una ayuda HTML.

            """ : """
            # Review and export

            ## Before delivery

            Open Problems with **Ctrl+J**. Point [this link](index.md) at a missing file, then correct it.

            ## Generate the files

            Open Export from the manual menu. Try the preview and generate a PDF and HTML help.

            """) + (es ? "\n```mermaid Flujo de trabajo\nflowchart LR\n A[Escribir] --> B[Revisar] --> C[Exportar]\n```"
                       : "\n```mermaid Workflow\nflowchart LR\n A[Write] --> B[Review] --> C[Export]\n```"));
    }
}
