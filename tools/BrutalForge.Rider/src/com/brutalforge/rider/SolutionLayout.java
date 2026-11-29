package com.brutalforge.rider;

import java.io.StringReader;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import javax.xml.parsers.DocumentBuilderFactory;
import org.w3c.dom.Document;
import org.w3c.dom.Element;
import org.xml.sax.InputSource;

/** Keeps existing solution text intact, including unrelated projects and comments. */
final class SolutionLayout {
    /** A plugin name is a C# namespace: dot-separated identifiers, such as BrutalForge.Water. */
    static final String PLUGIN_NAME = "[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)*";
    /** Folder under Plugins/ for a plugin: its name without a "BrutalForge." prefix (same rule as BrutalForge.Cli new-plugin). */
    /** The tracked engine-only solution must not list games or plugins; they belong in the generated BrutalForge.slnx. */
    static boolean isEngineOnly(Path solution) { return solution.getFileName().toString().equalsIgnoreCase("BrutalForge.Engine.slnx"); }
    static String pluginFolder(String name) { return name.startsWith("BrutalForge.") ? name.substring("BrutalForge.".length()) : name; }

    static Document parse(String xml) throws Exception {
        var factory = DocumentBuilderFactory.newInstance();
        factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true);
        return factory.newDocumentBuilder().parse(new InputSource(new StringReader(xml.replace("\uFEFF", ""))));
    }

    static List<String> projects(Path solution, Path gameSolution) throws Exception {
        var result = new ArrayList<String>();
        var nodes = parse(Files.readString(gameSolution)).getElementsByTagName("Project");
        for (int i = 0; i < nodes.getLength(); i++) {
            var project = gameSolution.getParent().resolve(((Element)nodes.item(i)).getAttribute("Path").replace('\\', '/')).normalize();
            if (!project.startsWith(gameSolution.getParent()) || !Files.isRegularFile(project))
                throw new IllegalArgumentException("Generated project is missing or outside the game: " + project);
            result.add(solution.getParent().relativize(project).toString().replace('\\', '/'));
        }
        if (result.size() != 3) throw new IllegalArgumentException("Expected the Game, Editor and Player projects.");
        return result;
    }

    static String addGame(String xml, String name, List<String> projects) throws Exception {
        if (!name.matches("[A-Za-z_][A-Za-z0-9_]*")) throw new IllegalArgumentException("Use a C# identifier for the game name.");
        var document = parse(xml);
        if (!document.getDocumentElement().getTagName().equals("Solution"))
            throw new IllegalArgumentException("The open solution must use the .slnx format.");
        var folders = document.getElementsByTagName("Folder");
        String folder = "/Games/" + name + "/";
        for (int i = 0; i < folders.getLength(); i++)
            if (((Element)folders.item(i)).getAttribute("Name").equalsIgnoreCase(folder))
                throw new IllegalArgumentException("The solution already contains " + folder);
        var existing = document.getElementsByTagName("Project");
        for (int i = 0; i < existing.getLength(); i++) {
            String path = ((Element)existing.item(i)).getAttribute("Path").replace('\\', '/');
            for (String project : projects)
                if (project.equalsIgnoreCase(path)) throw new IllegalArgumentException("Project already belongs to the solution: " + path);
        }
        var newline = xml.contains("\r\n") ? "\r\n" : "\n";
        var block = new StringBuilder("  <Folder Name=\"").append(folder).append("\">").append(newline);
        for (String project : projects)
            block.append("    <Project Path=\"").append(escape(project)).append("\" />").append(newline);
        block.append("  </Folder>").append(newline);
        int end = xml.lastIndexOf("</Solution>");
        if (end < 0) {
            // An empty solution may be serialized as <Solution />.
            if (document.getDocumentElement().hasChildNodes()) throw new IllegalArgumentException("Cannot locate the solution closing tag.");
            String result = "<Solution>" + newline + block + "</Solution>" + newline;
            parse(result);
            return result;
        }
        String result = xml.substring(0, end) + block + xml.substring(end);
        parse(result);
        return result;
    }

    /**
     * Adds projects to a solution folder such as "/Plugins/", creating the folder when missing.
     * Solution folders are flat in .slnx text (nesting is expressed by the folder name), so the
     * projects go before the folder's own closing tag; the rest of the text is kept as it was.
     */
    static String addToFolder(String xml, String folder, List<String> projects) throws Exception {
        var document = parse(xml);
        if (!document.getDocumentElement().getTagName().equals("Solution"))
            throw new IllegalArgumentException("The open solution must use the .slnx format.");
        var existing = document.getElementsByTagName("Project");
        for (int i = 0; i < existing.getLength(); i++) {
            String path = ((Element)existing.item(i)).getAttribute("Path").replace('\\', '/');
            for (String project : projects)
                if (project.equalsIgnoreCase(path)) throw new IllegalArgumentException("Project already belongs to the solution: " + path);
        }
        var newline = xml.contains("\r\n") ? "\r\n" : "\n";
        var lines = new StringBuilder();
        for (String project : projects)
            lines.append("    <Project Path=\"").append(escape(project)).append("\" />").append(newline);
        var opening = java.util.regex.Pattern.compile("<Folder\\s+Name=\"" + java.util.regex.Pattern.quote(folder) + "\"\\s*(/?)>",
            java.util.regex.Pattern.CASE_INSENSITIVE).matcher(xml);
        String result;
        if (opening.find()) {
            if (opening.group(1).equals("/")) {
                result = xml.substring(0, opening.start()) + "<Folder Name=\"" + folder + "\">" + newline + lines + "  </Folder>" + xml.substring(opening.end());
            } else {
                int close = xml.indexOf("</Folder>", opening.end());
                if (close < 0) throw new IllegalArgumentException("Cannot locate the end of solution folder " + folder);
                int lineStart = xml.lastIndexOf('\n', close) + 1;
                // Insert on its own line before an indented closing tag; otherwise directly before the tag.
                int at = xml.substring(lineStart, close).isBlank() ? lineStart : close;
                String prefix = at == close ? newline : "";
                result = xml.substring(0, at) + prefix + lines + xml.substring(at);
            }
        } else {
            String block = "  <Folder Name=\"" + escape(folder) + "\">" + newline + lines + "  </Folder>" + newline;
            int end = xml.lastIndexOf("</Solution>");
            if (end < 0) {
                if (document.getDocumentElement().hasChildNodes()) throw new IllegalArgumentException("Cannot locate the solution closing tag.");
                result = "<Solution>" + newline + block + "</Solution>" + newline;
            } else result = xml.substring(0, end) + block + xml.substring(end);
        }
        parse(result);
        return result;
    }

    private static String escape(String value) {
        return value.replace("&", "&amp;").replace("\"", "&quot;").replace("<", "&lt;").replace(">", "&gt;");
    }
}
